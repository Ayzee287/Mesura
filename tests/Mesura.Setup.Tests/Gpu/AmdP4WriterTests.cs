using Mesura.Core.GpuControl;
using Mesura.Platform.Tests.Gpu;
using Mesura.Platform.Windows.Gpu.Adlx;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 P4 (research 03-D, 11, 12 §7 P4): the AMD writer's frame rate target control (FRTC), and SmartAccess Memory and FreeSync with the gaming-GPU check, against the fake ADLX with the real ABI.
/// Record first, the target's identity checked in the session that writes, the whole 3D group read beside the target and put back, FRTC never kept at the cost of Anti-Lag, exact undo, and every
/// failure the brief lists. Model validation only: nothing here touches a real Radeon (HW-A2..A5 are the owner's).
/// </summary>
[Collection("fake-adlx")]
public sealed class AmdP4WriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-amd-p4-").FullName;
    private GpuRoleAssessment _roles = RadeonDesktop();
    private long _tick;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SetupStore Store => new(_dir, legacyRoot: null);

    private AmdGpuChanger Changer(SetupStore? store = null) =>
        new(store ?? Store, static () => FakeAdlx.EntryPoints(), () => new DateTimeOffset(2026, 11, 27, 5, 0, 0, TimeSpan.Zero).AddMilliseconds(++_tick), () => _roles);

    private static GpuAdapterFact Adapter(string luid, string name, int vendor, int device, bool integrated) => new(luid, name, vendor, device, 0xC0, integrated, true, "1.0", 0);

    private static GpuRoleAssessment RadeonDesktop() => GpuRoles.Assess([Adapter("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false)], null, ["A"]);

    private static FakeGpu Radeon(bool antiLagOn = false, bool frtcOn = false, string device = "7550", string name = "AMD Radeon RX 9070 XT", bool frtcTurnsAntiLagOff = false, FakeFeature? frtc = null,
        AdlxResult fpsWrite = AdlxResult.Ok)
    {
        var gpu = new FakeGpu { Name = name, DeviceId = device, AntiLagLevel = 0, FrtcTurnsAntiLagOff = frtcTurnsAntiLagOff, FrtcFpsWriteResult = fpsWrite };
        gpu.Features["antilag"] = new FakeFeature(Enabled: antiLagOn);
        gpu.Features["frtc"] = frtc ?? new FakeFeature(Enabled: frtcOn);
        gpu.Features["chill"] = new FakeFeature(Enabled: false);
        return gpu;
    }

    private static AmdChange Frtc(int fps, int gpu = 0) => new(GpuFeature.FrameRateTarget, gpu, null, true, fps);

    private static FakeGpu Gpu0 => FakeAdlx.Gpus[0];

    // ---- the frame rate target -------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Frtc_is_recorded_written_value_first_read_back_and_undone_exactly()
    {
        FakeAdlx.Reset(Radeon());

        var applied = Changer().Apply(Frtc(141));

        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(["frtc.fps=141", "frtc=True"], FakeAdlx.Writes);
        var record = applied.Record!;
        Assert.Equal(GpuFeature.FrameRateTarget, record.Feature);
        Assert.False(record.Before.Enabled);
        Assert.Equal(120, record.Before.Value);
        Assert.Equal(141, record.RequestedValue);
        Assert.EndsWith("-gpu-frameratetarget", record.Id, StringComparison.Ordinal);
        Assert.Contains("AntiLag", record.RelatedBefore.Keys);
        Assert.Contains("EnhancedSync", record.RelatedBefore.Keys);

        var undo = Changer().Revert(record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.Equal(120, Gpu0.FrtcFps);
        Assert.False(Gpu0.Features["frtc"].Enabled);
        Assert.Equal(["frtc.fps=141", "frtc=True", "frtc.fps=120", "frtc=False"], FakeAdlx.Writes);
    }

    [Fact]
    public void The_preview_says_what_a_manual_limit_means_and_that_nothing_is_verified_on_a_real_card()
    {
        FakeAdlx.Reset(Radeon(antiLagOn: true));

        var preview = Changer().Preview(Frtc(141));

        Assert.Equal(GpuChangeStatus.NotWritten, preview.Status);
        Assert.Contains(preview.Preview!.SideEffects, e => e.Contains("without variable refresh", StringComparison.Ordinal) && e.Contains("Policy 11", StringComparison.Ordinal));
        Assert.Contains(preview.Preview.SideEffects, e => e.Contains("Anti-Lag stays on", StringComparison.Ordinal));
        Assert.Contains(preview.Preview.SideEffects, e => e.Contains("Validation (AMD): checked against a model only", StringComparison.Ordinal));
        Assert.Empty(FakeAdlx.Writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(500)]
    [InlineData(20)]
    public void A_frame_rate_target_without_a_value_or_outside_the_drivers_range_is_refused_before_anything(int? fps)
    {
        FakeAdlx.Reset(Radeon());

        var outcome = Changer().Apply(new AmdChange(GpuFeature.FrameRateTarget, 0, null, true, fps));

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Empty(Store.ListGpuChanges());
    }

    [Fact]
    public void Frtc_that_turns_anti_lag_off_is_put_back_and_anti_lag_stays_on()
    {
        FakeAdlx.Reset(Radeon(antiLagOn: true, frtcTurnsAntiLagOff: true));

        var outcome = Changer().Apply(Frtc(141));

        Assert.Equal(GpuChangeStatus.Failed, outcome.Status);
        Assert.Contains("turned Anti-Lag off", outcome.Message, StringComparison.Ordinal);
        Assert.True(Gpu0.Features["antilag"].Enabled);    // Anti-Lag has priority (policy 11 §5, R14)
        Assert.False(Gpu0.Features["frtc"].Enabled);
        Assert.Equal(120, Gpu0.FrtcFps);
        Assert.Contains("antilag=True", FakeAdlx.Writes);
        Assert.Equal(GpuChangeStatus.Reverted, outcome.Record!.Status);
    }

    [Fact]
    public void A_write_that_stops_after_the_value_is_put_back_whole()
    {
        FakeAdlx.Reset(Radeon(frtc: new FakeFeature(Enabled: false, WriteResult: AdlxResult.Fail)));   // SetFPS takes, SetEnabled is refused

        var outcome = Changer().Apply(Frtc(141));

        Assert.Equal(GpuChangeStatus.Failed, outcome.Status);
        Assert.Equal(120, Gpu0.FrtcFps);                // the value went back too
        Assert.False(Gpu0.Features["frtc"].Enabled);
        Assert.Equal(["frtc.fps=141", "frtc=True", "frtc.fps=120"], FakeAdlx.Writes);
    }

    [Fact]
    public void A_refused_value_leaves_the_switch_alone()
    {
        FakeAdlx.Reset(Radeon(fpsWrite: AdlxResult.InvalidArgs));

        var outcome = Changer().Apply(Frtc(141));

        Assert.Equal(GpuChangeStatus.Failed, outcome.Status);
        Assert.Equal(["frtc.fps=141"], FakeAdlx.Writes);   // never turned on
        Assert.False(Gpu0.Features["frtc"].Enabled);
        Assert.Equal(120, Gpu0.FrtcFps);
    }

    [Fact]
    public void A_frame_rate_target_changed_after_mesura_wrote_it_is_left_alone_by_the_undo()
    {
        FakeAdlx.Reset(Radeon());
        var applied = Changer().Apply(Frtc(141));
        Gpu0.FrtcFps = 90;   // set in Adrenalin afterwards
        FakeAdlx.Writes.Clear();

        var undo = Changer().Revert(applied.Record!.Id, apply: true);

        Assert.Equal(GpuChangeStatus.NotWritten, undo.Status);
        Assert.Contains("changed after Mesura wrote it", undo.Message, StringComparison.Ordinal);
        Assert.Equal(90, Gpu0.FrtcFps);
        Assert.Empty(FakeAdlx.Writes);
    }

    [Fact]
    public void An_interrupted_frtc_change_is_put_back_from_its_record()
    {
        FakeAdlx.Reset(Radeon());
        const string id = "20261127T0500001234567Z-gpu-frameratetarget";
        var record = new GpuChangeRecord(id, DateTimeOffset.UtcNow, "AMD", GpuFeature.FrameRateTarget, "AMD Radeon RX 9070 XT", 2560, null, null, true,
            new GpuFeatureState(true, false, Value: 120), new Dictionary<string, GpuFeatureState>(), GpuChangeStatus.Written, "Recorded before the write.", null, null, 141);
        Store.WriteGpuChange(id, record.ToJson());
        Gpu0.FrtcFps = 141;                                                   // the process died after the driver took it
        Gpu0.Features["frtc"] = Gpu0.Features["frtc"] with { Enabled = true };

        var undo = Changer().Revert(id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.Equal(120, Gpu0.FrtcFps);
        Assert.False(Gpu0.Features["frtc"].Enabled);
    }

    // ---- crafted records never drive the driver (the P3 audit's rule, applied to the AMD undo) ----------------------------------------------------------------

    private static GpuChangeRecord Crafted(string id, GpuFeature feature, GpuFeatureState before, int? requestedValue = null, string vendor = "AMD", int? display = null) =>
        new(id, DateTimeOffset.UtcNow, vendor, feature, "AMD Radeon RX 9070 XT", 2560, null, display, true, before, new Dictionary<string, GpuFeatureState>(), GpuChangeStatus.Applied, "crafted", null,
            null, requestedValue);

    [Theory]
    [InlineData("anti-lag-with-a-value")]
    [InlineData("other-vendor")]
    [InlineData("id-of-another-switch")]
    [InlineData("negative-frame-rate")]
    [InlineData("freesync-without-display")]
    [InlineData("unknown-switch")]
    public void A_crafted_amd_record_is_refused_before_adlx_is_loaded_and_left_as_it_is(string kind)
    {
        FakeAdlx.Reset(Radeon(antiLagOn: true, frtcOn: true));
        const string id = "20261127T0600000000001Z-gpu-frameratetarget";
        var json = kind switch
        {
            "anti-lag-with-a-value" => Crafted("20261127T0600000000001Z-gpu-antilag", GpuFeature.AntiLag, new(true, false, 0, Value: 5)).ToJson(),
            "other-vendor" => Crafted(id, GpuFeature.FrameRateTarget, new(true, false, Value: 60), 141, vendor: "NVIDIA").ToJson(),
            "id-of-another-switch" => Crafted(id, GpuFeature.SmartAccessMemory, new(true, false)).ToJson(),
            "negative-frame-rate" => Crafted(id, GpuFeature.FrameRateTarget, new(true, true, Value: -5), 120).ToJson(),
            "freesync-without-display" => Crafted("20261127T0600000000001Z-gpu-freesync", GpuFeature.FreeSync, new(true, false)).ToJson(),
            _ => Crafted(id, GpuFeature.FrameRateTarget, new(true, false, Value: 60), 120).ToJson().Replace("\"Feature\": \"FrameRateTarget\"", "\"Feature\": 9", StringComparison.Ordinal),
        };
        var fileId = kind is "anti-lag-with-a-value" ? "20261127T0600000000001Z-gpu-antilag" : kind is "freesync-without-display" ? "20261127T0600000000001Z-gpu-freesync" : id;
        Store.WriteGpuChange(fileId, json);
        var loadsBefore = FakeAdlx.LoadCount;

        var undo = Changer().Revert(fileId, apply: true);

        Assert.Equal(GpuChangeStatus.Failed, undo.Status);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal(loadsBefore, FakeAdlx.LoadCount);   // amdadlx64.dll was not even loaded
        Assert.Equal(json, Store.ReadGpuChange(fileId));
    }

    [Fact]
    public void A_frame_rate_to_put_back_outside_the_drivers_range_is_never_written()
    {
        FakeAdlx.Reset(Radeon(frtcOn: true));
        Gpu0.FrtcFps = 141;
        const string id = "20261127T0600000000002Z-gpu-frameratetarget";
        Store.WriteGpuChange(id, Crafted(id, GpuFeature.FrameRateTarget, new(true, true, Value: 1000), 141).ToJson());

        var undo = Changer().Revert(id, apply: true);

        Assert.Equal(GpuChangeStatus.Failed, undo.Status);
        Assert.Contains("outside the driver's range", undo.Message, StringComparison.Ordinal);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal(141, Gpu0.FrtcFps);
    }

    // ---- the GPU games run on --------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Games_on_another_maker_or_an_unknown_gaming_gpu_write_nothing()
    {
        FakeAdlx.Reset(Radeon());
        var igpu = Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x7550, integrated: true);
        var rtx = Adapter("N", "NVIDIA GeForce RTX 3060 Laptop GPU", 0x10DE, 0x2560, integrated: false);

        _roles = GpuRoles.Assess([igpu, rtx], ["N", "I"], ["I"]);
        foreach (var change in new[] { Frtc(141), new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true), new AmdChange(GpuFeature.FreeSync, 0, 0, false), new AmdChange(GpuFeature.AntiLag, 0, null, true) })
        {
            var outcome = Changer().Apply(change);
            Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
            Assert.Contains("not on a Radeon GPU", outcome.Message, StringComparison.Ordinal);
        }

        _roles = GpuRoles.Assess([igpu, rtx], null, ["I"]);
        Assert.Contains("couldn't establish", Changer().Apply(Frtc(141)).Message, StringComparison.Ordinal);

        Assert.Empty(FakeAdlx.Writes);
        Assert.Empty(Store.ListGpuChanges());
    }

    [Fact]
    public void With_two_radeons_only_the_one_games_run_on_is_written_and_the_other_is_untouched()
    {
        FakeAdlx.Reset(Radeon(device: "164E", name: "AMD Radeon(TM) Graphics"), Radeon(device: "7550"));
        _roles = GpuRoles.Assess([Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x164E, integrated: true), Adapter("D", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false)],
            ["D", "I"], ["D"]);
        var igpuBefore = FakeAdlx.Gpus[0].Features.ToDictionary(p => p.Key, p => p.Value);

        var wrongGpu = Changer().Apply(Frtc(141, gpu: 0));
        Assert.Equal(GpuChangeStatus.NotWritten, wrongGpu.Status);
        Assert.Contains("is not established as", wrongGpu.Message, StringComparison.Ordinal);
        Assert.Empty(FakeAdlx.Writes);

        var right = Changer().Apply(Frtc(141, gpu: 1));
        Assert.Equal(GpuChangeStatus.Applied, right.Status);
        Assert.Equal(141, FakeAdlx.Gpus[1].FrtcFps);
        Assert.Equal(igpuBefore, FakeAdlx.Gpus[0].Features);   // nothing on the other GPU moved
        Assert.Equal(120, FakeAdlx.Gpus[0].FrtcFps);
    }

    [Fact]
    public void Two_identical_radeons_are_ambiguous_and_nothing_is_written()
    {
        FakeAdlx.Reset(Radeon(), Radeon());
        _roles = GpuRoles.Assess([Adapter("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false), Adapter("B", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false)],
            ["A", "B"], ["A"]);

        // Windows names a gaming adapter, but by PCI identity both ADLX GPUs are it: which one games run on can't be told, so neither is written (as the reading side says unknown, P1).
        foreach (var gpu in new[] { 0, 1 })
        {
            var outcome = Changer().Apply(Frtc(141, gpu));
            Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
            Assert.Contains("more than one GPU", outcome.Message, StringComparison.Ordinal);
        }

        Assert.Empty(FakeAdlx.Writes);
    }

    [Fact]
    public void Freesync_is_written_only_for_a_display_driven_by_the_gpu_games_run_on()
    {
        FakeAdlx.Reset(Radeon(device: "164E", name: "AMD Radeon(TM) Graphics"), Radeon(device: "7550"));
        FakeAdlx.Displays[0].Features["freesync"] = new FakeFeature(Enabled: false);
        _roles = GpuRoles.Assess([Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x164E, integrated: true), Adapter("D", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false)],
            ["D", "I"], ["I"]);
        FakeAdlx.DisplayGpuIndex = 0;   // the monitor is on the integrated GPU

        var refused = Changer().Apply(new AmdChange(GpuFeature.FreeSync, 1, 0, true));
        Assert.Equal(GpuChangeStatus.NotWritten, refused.Status);
        Assert.Contains("not driven by the GPU games run on", refused.Message, StringComparison.Ordinal);
        Assert.Empty(FakeAdlx.Writes);

        FakeAdlx.DisplayGpuIndex = 1;
        var applied = Changer().Apply(new AmdChange(GpuFeature.FreeSync, 1, 0, true));
        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(GpuChangeStatus.Reverted, Changer().Revert(applied.Record!.Id, apply: true).Status);
        Assert.False(FakeAdlx.Displays[0].Features["freesync"].Enabled);
    }

    [Fact]
    public void Sam_on_the_gaming_radeon_is_recorded_written_and_undone_and_a_restart_needed_is_never_applied()
    {
        var gpu = Radeon();
        gpu.Features["sam"] = new FakeFeature(Enabled: false);
        FakeAdlx.Reset(gpu);

        var applied = Changer().Apply(new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true));
        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Contains(applied.Preview!.SideEffects, e => e.Contains("Validation (AMD): checked against a model only", StringComparison.Ordinal));
        Assert.Equal(GpuChangeStatus.Reverted, Changer().Revert(applied.Record!.Id, apply: true).Status);

        var restart = Radeon();
        restart.Features["sam"] = new FakeFeature(Enabled: false, WriteResult: AdlxResult.ResetNeeded, WriteTakes: false);
        FakeAdlx.Reset(restart);
        Assert.NotEqual(GpuChangeStatus.Applied, Changer().Apply(new AmdChange(GpuFeature.SmartAccessMemory, 0, null, true)).Status);
    }

    // ---- failures before the driver -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void No_driver_or_a_driver_without_the_interface_writes_nothing()
    {
        var none = new AmdGpuChanger(Store, static () => null, null, () => _roles);
        Assert.Equal(GpuChangeStatus.Failed, none.Apply(Frtc(141)).Status);

        FakeAdlx.Reset(Radeon(frtc: new FakeFeature(Supported: false)));
        var unsupported = Changer().Apply(Frtc(141));
        Assert.Equal(GpuChangeStatus.NotWritten, unsupported.Status);
        Assert.Contains("not supported", unsupported.Message, StringComparison.Ordinal);

        FakeAdlx.Reset(Radeon(frtc: new FakeFeature(SupportedResult: AdlxResult.Fail)));
        Assert.Equal(GpuChangeStatus.NotWritten, Changer().Apply(Frtc(141)).Status);

        Assert.Empty(FakeAdlx.Writes);
    }

    [Fact]
    public void A_record_that_cannot_be_kept_stops_the_write_before_the_driver_is_touched()
    {
        FakeAdlx.Reset(Radeon());
        var blocked = Path.Combine(_dir, "blocked");
        Directory.CreateDirectory(blocked);
        File.WriteAllText(Path.Combine(blocked, "gpu"), "a file where the record folder should be");

        Assert.ThrowsAny<IOException>(() => Changer(new SetupStore(blocked, legacyRoot: null)).Apply(Frtc(141)));

        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal(120, Gpu0.FrtcFps);
    }

    [Fact]
    public void A_duplicate_change_id_is_refused_and_the_record_kept()
    {
        FakeAdlx.Reset(Radeon());
        const string id = "20261127T0500000000001Z-gpu-frameratetarget";
        Changer().Apply(Frtc(141), id);
        var kept = Store.ReadGpuChange(id);
        FakeAdlx.Writes.Clear();

        Assert.Equal(GpuChangeStatus.Failed, Changer().Apply(Frtc(100), id).Status);
        Assert.Equal(GpuChangeStatus.Failed, Changer().Apply(Frtc(100), "20261127T0500000000002Z-gpu-antilag").Status);
        Assert.Equal(kept, Store.ReadGpuChange(id));
        Assert.Empty(FakeAdlx.Writes);
    }
}
