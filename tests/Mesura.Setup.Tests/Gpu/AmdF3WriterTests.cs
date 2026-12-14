using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Platform.Windows.Gpu.Adlx;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F3 against the fake ADLX with the real ABI: Anti-Lag's before-image extended to the frame rate target (switch and value) and Enhanced Sync (F3-01), the command-line validation wording of SAM
/// and FreeSync (F3-03), and SmartAccess Memory waiting for a restart (F3-04). Whether a real driver turns the frame rate target or Enhanced Sync off beside Anti-Lag is unknown (R14): the fake
/// models both a driver that does and one that doesn't. Model validation only; nothing here touches a real Radeon (HW-A1, HW-A3, HW-A5 are the owner's).
/// </summary>
[Collection("fake-adlx")]
public sealed class AmdF3WriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-amd-f3-").FullName;
    private long _tick;

    public void Dispose()
    {
        FakeAdlx.BeforeWrite = null;
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private AmdGpuChanger Changer() =>
        new(Store, static () => FakeAdlx.EntryPoints(), () => new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero).AddMilliseconds(++_tick),
            static () => GpuRoles.Assess([new GpuAdapterFact("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, 0xC0, false, true, "32.0.21025.1001", 0)], null, ["A"]));

    /// <summary>A Radeon with Anti-Lag off, Chill off, the frame rate target on at 141 FPS and Enhanced Sync on; the driver turns off what <paramref name="antiLagTurnsOff"/> names.</summary>
    private static FakeGpu Radeon(string[]? antiLagTurnsOff = null, int? antiLagSetsFps = null, FakeFeature? frtc = null, FakeFeature? enhancedSync = null)
    {
        var gpu = new FakeGpu
        {
            Name = "AMD Radeon RX 9070 XT", DeviceId = "7550", AntiLagLevel = 0, FrtcFps = 141, AntiLagTurnsOff = antiLagTurnsOff ?? [], AntiLagSetsFrtcFps = antiLagSetsFps,
        };
        gpu.Features["antilag"] = new FakeFeature(Enabled: false);
        gpu.Features["chill"] = new FakeFeature(Enabled: false);
        gpu.Features["frtc"] = frtc ?? new FakeFeature(Enabled: true);
        gpu.Features["enhancedsync"] = enhancedSync ?? new FakeFeature(Enabled: true);
        return gpu;
    }

    private static AmdChange AntiLag(bool on = true) => new(GpuFeature.AntiLag, 0, null, on);

    private static FakeGpu Gpu0 => FakeAdlx.Gpus[0];

    private static GpuChangeRecord Read(SetupStore store, string id) => GpuChangeRecord.FromJson(store.ReadGpuChange(id)!)!;

    private static void AssertClean()
    {
        Assert.Equal(0, FakeAdlx.LiveReferences);
        Assert.Equal(0, FakeAdlx.UnexpectedCalls);   // only the setters Mesura has business with, in their own slots
        Assert.Equal(0, FakeAdlx.CallsAfterTerminate);
        Assert.False(FakeAdlx.Initialised);
        Assert.Equal(FakeAdlx.LoadCount, FakeAdlx.UnloadCount);
    }

    // ---- F3-01: the frame rate target and Enhanced Sync beside Anti-Lag --------------------------------------------------------------------------------------

    [Fact]
    public void The_frame_rate_target_with_its_value_and_enhanced_sync_are_on_disk_before_the_driver_is_touched()
    {
        FakeAdlx.Reset(Radeon());
        GpuChangeRecord? atWrite = null;
        FakeAdlx.BeforeWrite = () => atWrite ??= Store.ListGpuChanges().Select(id => Read(Store, id)).SingleOrDefault();

        var applied = Changer().Apply(AntiLag());

        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.NotNull(atWrite);
        Assert.Equal(GpuChangeStatus.Written, atWrite!.Status);
        Assert.Equal(["Chill", "Boost", "EnhancedSync", "FrameRateTarget"], atWrite.RelatedBefore.Keys);
        Assert.Equal(true, atWrite.RelatedBefore["FrameRateTarget"].Enabled);
        Assert.Equal(141, atWrite.RelatedBefore["FrameRateTarget"].Value);
        Assert.Equal(true, atWrite.RelatedBefore["EnhancedSync"].Enabled);
        AssertClean();
    }

    [Fact]
    public void An_anti_lag_apply_that_turns_the_frame_rate_target_and_enhanced_sync_off_is_restored_on_undo()
    {
        FakeAdlx.Reset(Radeon(antiLagTurnsOff: ["frtc", "enhancedsync"]));

        var applied = Changer().Apply(AntiLag());

        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(false, applied.Record!.RelatedAfter!["FrameRateTarget"].Enabled);   // what the driver did beside it is in the record
        Assert.Equal(false, applied.Record.RelatedAfter["EnhancedSync"].Enabled);

        var plan = Changer().Revert(applied.Record.Id, apply: false);
        Assert.Contains("put FrameRateTarget back on", plan.Message, StringComparison.Ordinal);
        Assert.Contains("put EnhancedSync back on", plan.Message, StringComparison.Ordinal);

        var undone = Changer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.Equal(["antilag=True", "antilag=False", "enhancedsync=True", "frtc=True"], FakeAdlx.Writes);   // Anti-Lag off first, then the group as recorded
        Assert.False(Gpu0.Features["antilag"].Enabled);
        Assert.True(Gpu0.Features["frtc"].Enabled);
        Assert.True(Gpu0.Features["enhancedsync"].Enabled);
        Assert.Equal(141, Gpu0.FrtcFps);
        var kept = Read(Store, applied.Record.Id);
        Assert.Equal(GpuChangeStatus.Reverted, kept.Status);
        Assert.Equal(true, kept.RelatedAfter!["FrameRateTarget"].Enabled);   // read by a new session
        AssertClean();
    }

    [Fact]
    public void A_frame_rate_target_value_the_driver_moved_is_put_back_before_its_switch()
    {
        FakeAdlx.Reset(Radeon(antiLagTurnsOff: ["frtc"], antiLagSetsFps: 60));

        var applied = Changer().Apply(AntiLag());
        Assert.Equal(60, applied.Record!.RelatedAfter!["FrameRateTarget"].Value);

        var undone = Changer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.Equal(["antilag=True", "antilag=False", "frtc.fps=141", "frtc=True"], FakeAdlx.Writes);
        Assert.Equal(141, Gpu0.FrtcFps);
        Assert.True(Gpu0.Features["frtc"].Enabled);
        AssertClean();
    }

    [Fact]
    public void When_the_driver_leaves_them_alone_nothing_beside_anti_lag_is_written()
    {
        FakeAdlx.Reset(Radeon());

        var applied = Changer().Apply(AntiLag());
        var undone = Changer().Revert(applied.Record!.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.Equal(["antilag=True", "antilag=False"], FakeAdlx.Writes);   // restored only on a confirmed difference
        AssertClean();
    }

    [Fact]
    public void A_member_that_cant_be_read_is_never_written_on_a_guess_nor_reported_as_undone()
    {
        FakeAdlx.Reset(Radeon(antiLagTurnsOff: ["enhancedsync"]));
        var applied = Changer().Apply(AntiLag());
        Gpu0.Features["enhancedsync"] = Gpu0.Features["enhancedsync"] with { EnabledResult = AdlxResult.Fail };

        var undone = Changer().Revert(applied.Record!.Id, apply: true);

        Assert.DoesNotContain(FakeAdlx.Writes, w => w.StartsWith("enhancedsync=", StringComparison.Ordinal));   // an unread state is not a confirmed difference
        Assert.Equal(GpuChangeStatus.RevertIncomplete, undone.Status);                                         // and an unread member is not a confirmed restoration
        Assert.False(Gpu0.Features["antilag"].Enabled);
        AssertClean();
    }

    [Fact]
    public void A_put_back_the_driver_refuses_is_never_reported_as_undone()
    {
        FakeAdlx.Reset(Radeon(antiLagTurnsOff: ["frtc"]));
        var applied = Changer().Apply(AntiLag());
        Gpu0.Features["frtc"] = Gpu0.Features["frtc"] with { WriteResult = AdlxResult.Fail };

        var undone = Changer().Revert(applied.Record!.Id, apply: true);

        Assert.Equal(GpuChangeStatus.RevertIncomplete, undone.Status);
        Assert.Equal(GpuChangeStatus.RevertIncomplete, Read(Store, applied.Record.Id).Status);
        Assert.Contains("differs", undone.Message, StringComparison.Ordinal);

        // The record still holds the state from before, so a later undo (the driver accepting now) finishes it.
        Gpu0.Features["frtc"] = Gpu0.Features["frtc"] with { WriteResult = AdlxResult.Ok };
        Assert.Equal(GpuChangeStatus.Reverted, Changer().Revert(applied.Record.Id, apply: true).Status);
        Assert.True(Gpu0.Features["frtc"].Enabled);
        AssertClean();
    }

    [Fact]
    public void A_run_that_stopped_after_the_record_is_undone_exactly_from_it()
    {
        FakeAdlx.Reset(Radeon(antiLagTurnsOff: ["frtc", "enhancedsync"]));
        const string id = "20261204T0900000000001Z-gpu-antilag";
        string? atWrite = null;
        FakeAdlx.BeforeWrite = () => atWrite ??= Store.ReadGpuChange(id);
        _ = Changer().Apply(AntiLag(), id);
        FakeAdlx.BeforeWrite = null;
        Store.WriteGpuChange(id, atWrite!);   // the record as a crash leaves it: Written, the group from before, nothing after
        Assert.Equal(GpuChangeStatus.Written, Read(Store, id).Status);

        var undone = Changer().Revert(id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.False(Gpu0.Features["antilag"].Enabled);
        Assert.True(Gpu0.Features["frtc"].Enabled);
        Assert.True(Gpu0.Features["enhancedsync"].Enabled);
        var writes = FakeAdlx.Writes.Count;
        Assert.Equal(GpuChangeStatus.Reverted, Changer().Revert(id, apply: true).Status);   // a second undo has nothing to do and writes nothing
        Assert.Equal(writes, FakeAdlx.Writes.Count);
        AssertClean();
    }

    [Fact]
    public void A_record_from_06_undoes_as_before_and_never_touches_what_it_didnt_record()
    {
        // 0.6 to 0.9: Anti-Lag's group was Chill (and Boost) only. Its undo puts back Anti-Lag and Chill, and leaves the frame rate target and Enhanced Sync as they are now.
        FakeAdlx.Reset(Radeon(frtc: new FakeFeature(Enabled: false), enhancedSync: new FakeFeature(Enabled: false)));
        Gpu0.Features["antilag"] = new FakeFeature(Enabled: true);
        const string id = "20261104T120000123Z-gpu-antilag";
        Store.WriteGpuChange(id, """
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
              "RelatedBefore": { "Chill": { "Supported": true, "Enabled": true, "Level": null, "Note": null }, "Boost": { "Supported": false, "Enabled": null, "Level": null, "Note": null } },
              "Status": "Applied",
              "Detail": "Anti-Lag is on.",
              "After": { "Supported": true, "Enabled": true, "Level": 0, "Note": null },
              "RelatedAfter": { "Chill": { "Supported": true, "Enabled": false, "Level": null, "Note": null } }
            }
            """);

        var plan = Changer().Revert(id, apply: false);
        Assert.Equal("Would turn AntiLag off, then put Chill back on, and read it again in a new session.", plan.Message);

        var undone = Changer().Revert(id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.Equal(["antilag=False", "chill=True"], FakeAdlx.Writes);
        Assert.False(Gpu0.Features["frtc"].Enabled);
        Assert.False(Gpu0.Features["enhancedsync"].Enabled);
        AssertClean();
    }

    [Fact]
    public void The_preview_names_the_frame_rate_target_and_enhanced_sync_that_are_on()
    {
        FakeAdlx.Reset(Radeon());

        var preview = Changer().Preview(AntiLag()).Preview!;

        Assert.Contains(preview.SideEffects, e => e.Contains("frame rate target is on at 141 FPS", StringComparison.Ordinal) && e.Contains("puts it back on undo", StringComparison.Ordinal));
        Assert.Contains(preview.SideEffects, e => e.StartsWith("Enhanced Sync is on", StringComparison.Ordinal));
        Assert.Empty(FakeAdlx.Writes);
        Assert.Empty(Store.ListGpuChanges());
        AssertClean();
    }

    [Fact]
    public void The_frame_rate_target_still_never_costs_anti_lag()
    {
        // Policy 11 §5 / R14, unchanged by F3: a frame rate target that turns Anti-Lag off is put back and Anti-Lag stays on.
        FakeAdlx.Reset(new FakeGpu { Name = "AMD Radeon RX 9070 XT", DeviceId = "7550", AntiLagLevel = 0, FrtcFps = 120, FrtcTurnsAntiLagOff = true });
        Gpu0.Features["antilag"] = new FakeFeature(Enabled: true);
        Gpu0.Features["frtc"] = new FakeFeature(Enabled: false);

        var outcome = Changer().Apply(new AmdChange(GpuFeature.FrameRateTarget, 0, null, true, 141));

        Assert.NotEqual(GpuChangeStatus.Applied, outcome.Status);
        Assert.True(Gpu0.Features["antilag"].Enabled);
        Assert.False(Gpu0.Features["frtc"].Enabled);
        AssertClean();
    }

    // ---- F3-03: the command-line preview of the released SAM and FreeSync paths -------------------------------------------------------------------------------

    [Fact]
    public void The_command_line_preview_of_sam_and_freesync_says_they_are_held_back_until_their_check_passes_and_anti_lag_until_its_check_passes_again()
    {
        var gpu = Radeon();
        gpu.Features["sam"] = new FakeFeature(Enabled: false);
        FakeAdlx.Reset(gpu);
        FakeAdlx.Displays[0].Features["freesync"] = new FakeFeature(Enabled: false);

        var sam = Changer().Preview(new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true)).Preview!;
        var freesync = Changer().Preview(new AmdChange(GpuFeature.FreeSync, 0, 0, true)).Preview!;
        var antiLag = Changer().Preview(AntiLag()).Preview!;

        Assert.Contains(GraphicsValidation.Sentence(GraphicsValidation.CommandLineEntries[0]), sam.SideEffects);
        // F5-02 (owner decision D1): the preview still shows what a write would do, and says the write is held back until the check passes.
        Assert.Contains(sam.SideEffects, e => e.Contains("so it is held back until HW-A3 passes", StringComparison.Ordinal));
        Assert.Contains(freesync.SideEffects, e => e.Contains("so it is held back until HW-A5 passes", StringComparison.Ordinal));
        Assert.Contains(antiLag.SideEffects, e => e.Contains("so it is held back until HW-A1, HW-R1, HW-R2 passes again", StringComparison.Ordinal));
        Assert.Empty(FakeAdlx.Writes);
        AssertClean();
    }

    // ---- F3-04: SmartAccess Memory waiting for a restart ------------------------------------------------------------------------------------------------------

    private static FakeGpu SamNeedingRestart()
    {
        var gpu = Radeon();
        gpu.Features["sam"] = new FakeFeature(Enabled: false, WriteResult: AdlxResult.ResetNeeded, WriteTakes: false);
        return gpu;
    }

    [Fact]
    public void Undo_before_the_restart_withdraws_the_waiting_change_and_says_so()
    {
        FakeAdlx.Reset(SamNeedingRestart());
        var applied = Changer().Apply(new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true));
        Assert.Equal(GpuChangeStatus.RestartNeeded, applied.Status);

        var plan = Changer().Revert(applied.Record!.Id, apply: false);
        Assert.Contains("withdraw the change that waits for a restart", plan.Message, StringComparison.Ordinal);

        var undone = Changer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.Equal(["sam=True", "sam=False"], FakeAdlx.Writes);   // the state from before is written again
        Assert.Contains("waiting for a restart", undone.Message, StringComparison.Ordinal);
        Assert.Contains("withdrawn", undone.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("changed", undone.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(GpuChangeStatus.Reverted, Read(Store, applied.Record.Id).Status);
        AssertClean();
    }

    [Fact]
    public void A_withdrawal_the_driver_refuses_is_never_reported_as_undone()
    {
        FakeAdlx.Reset(SamNeedingRestart());
        var applied = Changer().Apply(new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true));
        Gpu0.Features["sam"] = Gpu0.Features["sam"] with { WriteResult = AdlxResult.Fail };

        var undone = Changer().Revert(applied.Record!.Id, apply: true);

        Assert.Equal(GpuChangeStatus.RevertIncomplete, undone.Status);
        Assert.Contains("may still take effect at the next restart", undone.Message, StringComparison.Ordinal);
        Assert.Equal(GpuChangeStatus.RevertIncomplete, Read(Store, applied.Record.Id).Status);
        AssertClean();
    }

    [Fact]
    public void A_sam_change_in_effect_or_another_switch_is_never_treated_as_waiting()
    {
        var gpu = Radeon();
        gpu.Features["sam"] = new FakeFeature(Enabled: false);
        FakeAdlx.Reset(gpu);
        var applied = Changer().Apply(new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true));
        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Gpu0.Features["sam"] = Gpu0.Features["sam"] with { Enabled = false };   // switched back by someone else since

        var undone = Changer().Revert(applied.Record!.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undone.Status);
        Assert.Equal(["sam=True"], FakeAdlx.Writes);   // nothing to write: an applied change is not a waiting one
        Assert.DoesNotContain("waiting", undone.Message, StringComparison.Ordinal);
        AssertClean();
    }
}
