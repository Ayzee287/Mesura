using Mesura.Core.GpuControl;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.AmdF3;

/// <summary>
/// 1.0 F3 in the engine and the pure rules: the validation wording of the released AMD command-line paths (F3-03) and SmartAccess Memory waiting for a restart (F3-04). Against the in-memory
/// Windows and a model of the drivers: model validation only, never a hardware validation (OD-5).
/// </summary>
public sealed class F3AmdTests
{
    // ---- F3-03: revalidation marking for the released SAM and FreeSync command-line writes --------------------------------------------------------------------

    [Theory]
    [InlineData("sam", "cli.amd-sam", "HW-A3")]
    [InlineData("freesync", "cli.amd-freesync", "HW-A5")]
    public void The_released_command_line_paths_have_their_own_entry_that_says_their_check_must_pass(string feature, string id, string procedure)
    {
        var entry = GraphicsValidation.ForCommandLine(GpuSetting.Amd, feature)!;

        Assert.Equal(id, entry.OperationId);
        Assert.True(entry.ReleasedUnvalidated);
        Assert.False(entry.RevalidationPending);                     // never a claim of an earlier hardware validation
        Assert.Equal(ValidationStatus.ModelVerified, entry.Status);
        Assert.False(entry.ValidatedInThisVersion);
        Assert.Equal(procedure, entry.Procedure);
        var sentence = GraphicsValidation.Sentence(entry);
        Assert.StartsWith("Validation (AMD): checked against a model only;", sentence, StringComparison.Ordinal);
        Assert.Contains("released as a command-line write before 1.0 without a hardware validation", sentence, StringComparison.Ordinal);
        Assert.Contains($"so it is held back until {procedure} passes", sentence, StringComparison.Ordinal);   // F5-02 (D1): held back, the sentence says so
        Assert.True(GraphicsValidation.CommandLineWriteHeldBack(GpuSetting.Amd, feature));                       // and the command line holds it back (switches off in tests)
        Assert.DoesNotContain("validated on real hardware", sentence, StringComparison.Ordinal);
        Assert.Same(entry, GraphicsValidation.For(id));
    }

    [Fact]
    public void The_other_command_line_writes_keep_the_catalog_entry_whose_hold_back_they_share()
    {
        Assert.Equal("gpu.amd-anti-lag-on", GraphicsValidation.ForCommandLine(GpuSetting.Amd, GpuSetting.AntiLag)!.OperationId);
        Assert.Contains("so it is held back until HW-A1, HW-R1, HW-R2 passes again", GraphicsValidation.Sentence(GraphicsValidation.ForCommandLine(GpuSetting.Amd, GpuSetting.AntiLag)!), StringComparison.Ordinal);
        Assert.Equal("gpu.amd-frtc-vrr-cap", GraphicsValidation.ForCommandLine(GpuSetting.Amd, GpuSetting.FrameRateTarget)!.OperationId);
        Assert.Equal("gpu.nvidia-power-max", GraphicsValidation.ForCommandLine(GpuSetting.Nvidia, "power-mode")!.OperationId);
        Assert.Null(GraphicsValidation.ForCommandLine(GpuSetting.Amd, "chill"));
    }

    [Fact]
    public void The_command_line_entries_are_kept_apart_from_the_catalog_entries_and_share_the_amd_switch_under_D1()
    {
        Assert.Equal(["cli.amd-sam", "cli.amd-freesync"], GraphicsValidation.CommandLineEntries.Select(e => e.OperationId));
        Assert.All(GraphicsValidation.CommandLineEntries, e => Assert.DoesNotContain(e, GraphicsValidation.Entries));
        Assert.All(GraphicsValidation.CommandLineEntries, e => Assert.Null(WindowsCatalog.Full.ById(e.OperationId)));
        // F5-02 (owner decision D1): the 0.6 command-line writes are no longer released; they need the AMD switch like every other AMD write until HW-A3 / HW-A5 pass.
        Assert.Equal(Mesura.Core.Support.Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch(GpuSetting.Amd, GpuSetting.SmartAccessMemory));
        Assert.Equal(Mesura.Core.Support.Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch(GpuSetting.Amd, GpuSetting.FreeSync));
        Assert.Equal(Mesura.Core.Support.Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch(GpuSetting.Amd, GpuSetting.AntiLag));
        Assert.Contains("held back until HW-A3", GraphicsValidation.Sentence("gpu.amd-sam-on"), StringComparison.Ordinal);   // the catalog operation stays held back
    }

    // ---- F3-04: SmartAccess Memory waiting for a restart --------------------------------------------------------------------------------------------------------

    private static GpuFeatureReading Amd(string? state) => new(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, null, null, null, GpuTarget.Gaming, null, state, null);

    private static FakeWindows AmdPc(bool restartNeeded = true)
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId) };
        pc.GpuValues["amd frtc"] = Amd("off");
        pc.GpuValues["amd sam"] = Amd("off");
        pc.GpuValues["amd freesync"] = Amd("off");
        if (restartNeeded)
        {
            pc.GpuValueRestartNeeded.Add("amd sam");
        }

        return pc;
    }

    private static WindowsOpOutcome Apply(FakeWindows pc) =>
        HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.amd-sam-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();

    private static WindowsOpOutcome Revert(FakeWindows pc, WindowsOpOutcome step) =>
        HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert([step], new MemoryJournal()).Single();

    [Fact]
    public void A_sam_change_the_driver_took_for_the_next_restart_is_recorded_as_waiting()
    {
        var pc = AmdPc();

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(Activation.Reboot, outcome.Activation);
        var change = Assert.Single(outcome.Changes);
        Assert.True(change.PendingRestart);
        Assert.Equal("off", change.Before);
        Assert.Equal("on", change.After);
        Assert.Equal("off", pc.GpuValues["amd sam"].State);   // the driver still reads the state from before
    }

    [Fact]
    public void Undo_before_the_restart_is_not_reported_as_an_external_change_and_withdraws_the_waiting_change()
    {
        var pc = AmdPc();
        var applied = Apply(pc);
        var id = applied.Changes.Single().Path!;

        var undone = Revert(pc, applied);

        Assert.Equal(WindowsOpStatus.Reverted, undone.Status);
        Assert.Contains($"gpu undo {id}", pc.Writes);                                         // the writer's own undo withdraws it
        Assert.DoesNotContain("changed since", undone.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("no longer at the value", undone.Detail, StringComparison.Ordinal);
        Assert.Contains(WindowsConfigurator.PendingRestartWithdrawn, undone.Detail, StringComparison.Ordinal);
        var restore = Assert.Single(undone.Changes);
        Assert.False(restore.PendingRestart);                                                  // the undo's own record is not a waiting change
        Assert.Equal("on", restore.Before);
        Assert.Equal("off", restore.After);
    }

    [Fact]
    public void Undo_after_the_restart_that_took_it_is_an_ordinary_undo_with_no_waiting_note()
    {
        var pc = AmdPc();
        var applied = Apply(pc);
        pc.GpuValues["amd sam"] = Amd("on");   // the restart: the driver applied it

        var undone = Revert(pc, applied);

        Assert.Equal(WindowsOpStatus.Reverted, undone.Status);
        Assert.DoesNotContain(WindowsConfigurator.PendingRestartWithdrawn, undone.Detail, StringComparison.Ordinal);
        Assert.Equal("off", pc.GpuValues["amd sam"].State);
    }

    [Fact]
    public void A_record_from_before_f3_without_the_mark_keeps_its_old_undo_behaviour()
    {
        var pc = AmdPc();
        var applied = Apply(pc);
        var old = applied with { Changes = [applied.Changes.Single() with { PendingRestart = false }] };

        var undone = Revert(pc, old);

        Assert.Equal(WindowsOpStatus.RevertSkipped, undone.Status);   // as in P7: nothing in the record says the state from before is Mesura's waiting change
        Assert.DoesNotContain(pc.Writes, w => w.StartsWith("gpu undo", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sam_change_in_effect_at_once_is_not_marked_waiting()
    {
        var pc = AmdPc(restartNeeded: false);

        var change = Apply(pc).Changes.Single();

        Assert.False(change.PendingRestart);
    }

    [Fact]
    public void Recovery_reads_a_waiting_change_as_in_place_never_as_not_made()
    {
        var pc = AmdPc();
        var change = Apply(pc).Changes.Single();

        Assert.Equal(ChangeState.InPlace, HeldBackEngine.Unguarded(pc, pc).Check(change));
        Assert.Equal(ChangeState.NotMade, HeldBackEngine.Unguarded(pc, pc).Check(change with { PendingRestart = false }));
    }

    [Fact]
    public void Drift_says_a_waiting_change_waits_and_raises_no_finding()
    {
        var pc = AmdPc();
        var change = Apply(pc).Changes.Single();

        var drift = ChangeDriftModel.Of("gpu.amd-sam-on", change, pc, WindowsCatalog.Default);

        Assert.Equal(DriftState.PendingRestart, drift.State);
        Assert.Equal("Drift.PendingRestart", ChangeDriftWords.State(drift).Key);
        Assert.Contains("waits for a restart", drift.English, StringComparison.Ordinal);
        Assert.Empty(DriftFindings.From([Run(change)], pc, WindowsCatalog.Default));   // nothing to act on: not a return to the old value, not someone else's change

        pc.GpuValues["amd sam"] = Amd("on");
        Assert.Equal(DriftState.AsSet, ChangeDriftModel.Of("gpu.amd-sam-on", change, pc, WindowsCatalog.Default).State);
        Assert.Equal(DriftState.BackToBefore, ChangeDriftModel.Of("gpu.amd-sam-on", change with { PendingRestart = false }, AmdPc(), WindowsCatalog.Default).State);
    }

    [Fact]
    public void The_mark_is_written_only_when_set_so_older_records_keep_their_shape()
    {
        var change = new RecordedChange(ChangeKind.GpuFeature, "x", null, "20261204T1200000000001Z-gpu-smartaccessmemory", "amd sam", null, "off", "on");
        var plain = System.Text.Json.JsonSerializer.Serialize(change);
        var waiting = System.Text.Json.JsonSerializer.Serialize(change with { PendingRestart = true });

        Assert.DoesNotContain("PendingRestart", plain, StringComparison.Ordinal);
        Assert.Contains("\"PendingRestart\":true", waiting, StringComparison.Ordinal);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<RecordedChange>(waiting)!.PendingRestart);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<RecordedChange>(plain)!.PendingRestart);
    }

    private static Mesura.Core.Setup.SetupRun Run(RecordedChange change)
    {
        var at = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        return Mesura.Core.Setup.SetupRun.Create(Mesura.Core.Setup.SetupRun.NewId(at, "windows-apply"), "windows-apply", null, Mesura.Core.Setup.SetupRun.Stamp(at),
            Mesura.Core.Setup.SetupRun.Stamp(at.AddSeconds(1)), [], [], [new WindowsOpOutcome("gpu.amd-sam-on", "SAM", WindowsOpStatus.Applied, "", Activation.Reboot, [change])]);
    }
}
