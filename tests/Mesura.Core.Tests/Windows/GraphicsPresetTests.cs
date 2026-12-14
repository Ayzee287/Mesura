using Mesura.Core.GpuControl;
using Mesura.Core.Hardware;
using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 P6, the variable-refresh set's rules (policy 11): the cap formula and the conditions, pure.
/// </summary>
public sealed class DisplaySyncTests
{
    [Theory]
    [InlineData(60, 59)]
    [InlineData(75, 73)]
    [InlineData(100, 97)]
    [InlineData(120, 116)]
    [InlineData(144, 138)]
    [InlineData(165, 157)]
    [InlineData(240, 224)]
    [InlineData(360, 324)]
    [InlineData(143.981, 138)]
    public void The_cap_is_policy_11s_formula(double hz, int cap) => Assert.Equal(cap, DisplaySync.Cap(hz));

    [Theory]
    [InlineData(29.9)]
    [InlineData(1000.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void No_cap_outside_the_range_of_real_displays(double hz) => Assert.Null(DisplaySync.Cap(hz));

    [Fact]
    public void Every_condition_holds_for_one_vrr_display_at_its_highest_rate_on_the_gaming_gpu()
    {
        var verdict = DisplaySync.Assess(SyncFixtures.Met(GpuRoles.NvidiaVendorId));
        Assert.True(verdict.SetHolds);
        Assert.Equal(138, verdict.Cap);
        Assert.True(verdict.AnyVrrActive);
    }

    [Fact]
    public void Two_displays_fail_the_set_and_each_per_display_condition()
    {
        var facts = SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(60, 60, output: @"\\.\DISPLAY2")] };
        var verdict = DisplaySync.Assess(facts);
        Assert.Equal((false, false, false, false), (verdict.Single, verdict.OnGamingGpu, verdict.VrrActive, verdict.AtHighestRefresh));
        Assert.False(verdict.SetHolds);
        Assert.True(verdict.AnyVrrActive); // the Windows switch needs no single display
    }

    [Fact]
    public void Unread_displays_make_every_display_condition_unknown()
    {
        var verdict = DisplaySync.Assess(SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Displays = null, DisplaysProblem = "unread" });
        Assert.Equal((null, null, null, null), (verdict.Single, verdict.OnGamingGpu, verdict.VrrActive, verdict.AtHighestRefresh));
        Assert.Null(verdict.Cap);
    }

    [Fact]
    public void A_hybrid_whose_panel_is_on_the_integrated_gpu_is_not_on_the_gaming_gpu()
    {
        var facts = new DisplaySyncFacts(SyncFixtures.Hybrid(GpuRoles.NvidiaVendorId), [SyncFixtures.Display(luid: SyncFixtures.OtherLuid)], null,
            SyncFixtures.Vrr("NVIDIA", (@"\\.\DISPLAY1", true, true)), null);
        Assert.False(DisplaySync.Assess(facts).OnGamingGpu);
    }

    [Fact]
    public void A_display_below_its_highest_rate_fails_and_its_cap_is_for_the_rate_now()
    {
        var facts = SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Displays = [SyncFixtures.Display(60, 144)] };
        var verdict = DisplaySync.Assess(facts);
        Assert.False(verdict.AtHighestRefresh);
        Assert.False(verdict.SetHolds);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, null, false)]
    [InlineData(true, null, null)]
    [InlineData(null, null, null)]
    public void Variable_refresh_is_on_only_when_the_driver_says_so(bool? possible, bool? enabled, bool? expected)
    {
        var facts = SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Vrr = SyncFixtures.Vrr("NVIDIA", (@"\\.\DISPLAY1", possible, enabled)) };
        Assert.Equal(expected, DisplaySync.Assess(facts).VrrActive);
    }

    [Fact]
    public void Nvidia_variable_refresh_is_tied_to_the_display_by_its_output_name()
    {
        var facts = SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Vrr = SyncFixtures.Vrr("NVIDIA", (@"\\.\DISPLAY7", true, true)) };
        Assert.Null(DisplaySync.Assess(facts).VrrActive); // NVIDIA's report is about another output: unknown, never assumed
    }

    [Fact]
    public void Amd_variable_refresh_needs_exactly_one_display_in_the_drivers_list()
    {
        var facts = SyncFixtures.Met(GpuRoles.AmdVendorId) with { Vrr = SyncFixtures.Vrr("AMD", ("", true, true), ("", true, true)) };
        Assert.Null(DisplaySync.Assess(facts).VrrActive);
        Assert.True(DisplaySync.Assess(SyncFixtures.Met(GpuRoles.AmdVendorId)).VrrActive);
    }

    [Fact]
    public void An_intel_gaming_gpu_has_no_writer_for_the_set_and_unknown_roles_decide_nothing()
    {
        Assert.False(DisplaySync.Assess(SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Roles = SyncFixtures.Roles(GpuRoles.IntelVendorId) }).VrrActive);
        var unknown = new GpuRoleAssessment([], null, GpuRoleBasis.OrderUnreadable, "unread", []);
        var verdict = DisplaySync.Assess(SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Roles = unknown });
        Assert.Null(verdict.OnGamingGpu);
        Assert.Null(verdict.VrrActive);
    }
}

/// <summary>
/// 1.0 P6, the Graphics operations of Reference and Maximum in the catalog: the allow-list (OD-4, OD-6: no Ultra, no image quality), the variable-refresh set's shape (policy 11: both or neither, never
/// V-Sync alone or forced off), the conditions it must declare, and the hold-back (OD-5).
/// </summary>
public sealed class GraphicsCatalogTests
{
    private static WindowsOperation Op(string id) => WindowsCatalog.Full.ById(id)!;

    private static string Catalog(string gpuJson, string extra = "") => $$"""
        { "kind": "Mesura.WindowsCatalog", "schemaVersion": 5, "operations": [ {
          "id": "x.gpu", "name": "x", "description": "x", "risk": "systemConfiguration", {{extra}}
          "gpu": [ {{gpuJson}} ] } ] }
        """;

    private const string Conditions = """ "requires": [ "singleDisplay", "displayOnGamingGpu", "vrrActive", "refreshAtMax" ], """;

    [Fact]
    public void The_allow_list_is_exactly_the_researched_settings_and_nothing_of_od4()
    {
        Assert.Equal(
            ["amd antilag", "amd antilag", "amd frtc", "amd sam", "amd freesync", "nvidia power-mode", "nvidia low-latency", "nvidia shader-cache-size", "nvidia frame-limit", "nvidia vsync"],
            GpuSetting.Allowed.Select(s => s.Target));
        Assert.Equal(["FORCEON"], GpuSetting.Allowed.Where(s => s.Feature == "vsync").Select(s => s.Value!));
        Assert.Equal("1", GpuSetting.Allowed.Single(s => s.Feature == "low-latency").Value); // On; Ultra has no public id (OD-6)
        string[] od4 = ["dlss", "nis", "afmf", "rsr", "boost", "sharpening", "ris", "aniso", "fxaa", "mfaa", "texture", "vsr", "scaling", "tessellation", "autohdr", "chill", "enhancedsync", "wfvr"];
        Assert.DoesNotContain(GpuSetting.Allowed, s => od4.Any(x => s.Feature.Contains(x, StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("""{ "vendor": "nvidia", "feature": "vsync", "enabled": true, "value": "FORCEON" }""", Conditions, "frame limit")]
    [InlineData("""{ "vendor": "nvidia", "feature": "vsync", "enabled": true, "value": "FORCEOFF" }""", Conditions, "isn't one")]
    [InlineData("""{ "vendor": "nvidia", "feature": "vsync", "enabled": true, "value": "FORCEON" }, { "vendor": "nvidia", "feature": "frame-limit", "enabled": true, "value": "vrr-cap" }""", Conditions, "only after")]
    [InlineData("""{ "vendor": "nvidia", "feature": "frame-limit", "enabled": true, "value": "vrr-cap" }""", Conditions, "both or neither")]
    [InlineData("""{ "vendor": "nvidia", "feature": "frame-limit", "enabled": true, "value": "vrr-cap" }, { "vendor": "nvidia", "feature": "vsync", "enabled": true, "value": "FORCEON" }""", "", "policy 11")]
    [InlineData("""{ "vendor": "nvidia", "feature": "frame-limit", "enabled": true, "value": "120" }""", Conditions, "isn't one")]
    [InlineData("""{ "vendor": "amd", "feature": "frtc", "enabled": true, "value": "vrr-cap" }""", "", "policy 11")]
    [InlineData("""{ "vendor": "amd", "feature": "frtc", "enabled": true, "value": "120" }""", Conditions, "isn't one")]
    [InlineData("""{ "vendor": "amd", "feature": "freesync", "enabled": true }""", "", "singleDisplay")]
    [InlineData("""{ "vendor": "nvidia", "feature": "low-latency", "enabled": true, "value": "0" }""", "", "isn't one")]
    [InlineData("""{ "vendor": "nvidia", "feature": "power-mode", "enabled": true, "value": "PREFER_MIN" }""", "", "isn't one")]
    [InlineData("""{ "vendor": "amd", "feature": "chill", "enabled": true }""", "", "isn't one")]
    [InlineData("""{ "vendor": "nvidia", "feature": "dlss-override", "enabled": true, "value": "1" }""", "", "isn't one")]
    [InlineData("""{ "vendor": "amd", "feature": "sam", "enabled": true }, { "vendor": "nvidia", "feature": "power-mode", "enabled": true, "value": "PREFER_MAX" }""", "", "one maker")]
    public void An_edited_catalog_cannot_shape_the_gpu_settings_otherwise(string gpu, string extra, string reason)
    {
        var e = Assert.Throws<FormatException>(() => WindowsCatalog.Parse(Catalog(gpu, extra)));
        Assert.Contains(reason, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_variable_refresh_sets_declare_policy_11s_conditions()
    {
        DeviceRequirement[] conditions = [DeviceRequirement.SingleDisplay, DeviceRequirement.DisplayOnGamingGpu, DeviceRequirement.VrrActive, DeviceRequirement.RefreshAtMax];
        Assert.All(new[] { "gpu.nvidia-vrr-set", "gpu.amd-frtc-vrr-cap" }, id => Assert.True(conditions.All(Op(id).Requirements.Contains), id));
        Assert.Equal(["frame-limit", "vsync"], Op("gpu.nvidia-vrr-set").GpuSettings.Select(g => g.Feature));
        Assert.Contains(DeviceRequirement.AnyVrrActive, Op("display.windows-vrr-on").Requirements);
        Assert.DoesNotContain(DeviceRequirement.SingleDisplay, Op("display.windows-vrr-on").Requirements); // policy 11 §3: any VRR display
    }

    [Fact]
    public void Every_graphics_operation_not_validated_in_this_version_is_held_back_and_listed()
    {
        // F5-02 (owner decision D1): validated in this version, not merely in an earlier one: Anti-Lag (validated in 0.6, written journal-first since P2) is held back too.
        foreach (var entry in GraphicsValidation.Entries)
        {
            Assert.NotNull(WindowsCatalog.Full.ById(entry.OperationId));
            Assert.Equal(!entry.ValidatedInThisVersion, WindowsCatalog.IsWithheld(entry.OperationId));
            Assert.Equal(entry.ValidatedInThisVersion, WindowsCatalog.Default.ById(entry.OperationId) is not null);
        }
        Assert.True(WindowsCatalog.IsWithheld("gpu.amd-anti-lag-on"));

        // Nothing in the product's catalog, presets or levels is a graphics operation below hardware-validated (OD-5, final audit 12 §4.3).
        Assert.All(WindowsCatalog.Default.Operations, o => Assert.True(GraphicsValidation.Releasable(o.Id), o.Id));
        Assert.All(WindowsCatalog.Default.Presets.SelectMany(p => p.OperationIds.Concat(p.OptionalIds)), id => Assert.True(GraphicsValidation.Releasable(id), id));
        Assert.All(OptimizationProfiles.Default.Profiles.SelectMany(p => p.Entries), e => Assert.True(GraphicsValidation.Releasable(e.OperationId), e.OperationId));

        // Every held-back graphics operation has a status and a hardware procedure, and none claims hardware validation it lacks.
        Assert.All(WindowsCatalog.WithheldIds, id => Assert.False(GraphicsValidation.For(id)!.ValidatedInThisVersion, id));
        Assert.All(WindowsCatalog.WithheldIds.Where(id => GraphicsValidation.For(id)!.Status == ValidationStatus.HardwareValidated),
            id => Assert.True(GraphicsValidation.For(id)!.RevalidationPending, id));   // a held-back writer validated earlier says it must pass again
        Assert.All(GraphicsValidation.Entries, e => Assert.StartsWith("HW-", e.Procedure, StringComparison.Ordinal));
    }

    [Fact]
    public void The_full_levels_mirror_their_presets_and_name_the_graphics_operations_as_researched()
    {
        foreach (var id in new[] { "recommended-gaming", "maximum-performance" })
        {
            Assert.Equal(OptimizationProfiles.Full.ById(id)!.DefaultIds, WindowsCatalog.Full.PresetById(id)!.OperationIds);
        }

        var reference = OptimizationProfiles.Full.ById("recommended-gaming")!;
        var maximum = OptimizationProfiles.Full.ById("maximum-performance")!;

        // Reference: only Windows' windowed optimizations (07-I); nothing of sync, VRR or a driver (policy 11 §2).
        Assert.Equal(["display.windowed-optimizations-on"], reference.Entries.Where(e => GraphicsValidation.For(e.OperationId) is not null && e.OperationId != "gpu.amd-anti-lag-on").Select(e => e.OperationId));

        // Maximum: every researched Graphics operation, by default (OD-6: power mode and Low Latency by default), each for its own maker.
        string[] expected = ["gpu.amd-anti-lag-on", "gpu.amd-freesync-on", "gpu.amd-sam-on", "gpu.amd-frtc-vrr-cap", "gpu.nvidia-power-max", "gpu.nvidia-low-latency-on",
            "gpu.nvidia-shader-cache-unlimited", "gpu.nvidia-vrr-set", "display.windowed-optimizations-on", "display.windows-vrr-on"];
        Assert.Equal(expected, maximum.Entries.Where(e => GraphicsValidation.For(e.OperationId) is not null).Select(e => e.OperationId));
        Assert.All(maximum.Entries.Where(e => e.OperationId.StartsWith("gpu.nvidia-", StringComparison.Ordinal)), e => Assert.Equal("nvidia", e.When!.Gpu));
        Assert.All(maximum.Entries.Where(e => e.OperationId.StartsWith("gpu.amd-", StringComparison.Ordinal)), e => Assert.Equal("amd", e.When!.Gpu));
        Assert.All(maximum.Entries.Where(e => GraphicsValidation.For(e.OperationId) is not null), e => Assert.True(e.SideEffects, e.OperationId)); // their costs are shown beside them

        // The product's levels don't name what is held back.
        Assert.DoesNotContain(OptimizationProfiles.Default.ById("maximum-performance")!.Entries, e => WindowsCatalog.IsWithheld(e.OperationId));
        Assert.DoesNotContain(OptimizationProfiles.Default.ById("recommended-gaming")!.Entries, e => WindowsCatalog.IsWithheld(e.OperationId));
    }

    [Fact]
    public void A_default_entry_whose_value_is_known_from_community_sources_is_one_held_back_until_its_hardware_check()
    {
        // The rule of profiles.json: a default entry's stored value is documented, verified or confirmed by an effect check. The Windows tokens are the exception while held back: HW-W1 is what
        // makes their storage verified, so they can't reach the product as default entries before it.
        var community = OptimizationProfiles.Full.Profiles.SelectMany(p => p.Entries).Where(e => e.Role == EntryRole.Default)
            .Select(e => WindowsCatalog.Full.ById(e.OperationId)!).Where(o => o.Basis == ValueBasis.Community && o.Effect is null).Select(o => o.Id).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(["display.windowed-optimizations-on", "display.windows-vrr-on"], community);
        Assert.All(community, id => Assert.True(WindowsCatalog.IsWithheld(id)));
    }

    [Fact]
    public void No_preset_ever_forces_vsync_off_or_sets_a_cap_without_vrr()
    {
        var gpu = WindowsCatalog.Full.Operations.SelectMany(o => o.GpuSettings.Select(g => (Op: o, Setting: g))).ToList();
        Assert.DoesNotContain(gpu, x => x.Setting.Feature == "vsync" && x.Setting.Value != "FORCEON");
        Assert.All(gpu.Where(x => x.Setting.Computed || x.Setting.Feature is "vsync" or "frame-limit" or GpuSetting.FrameRateTarget), x => Assert.Contains(DeviceRequirement.VrrActive, x.Op.Requirements));
    }
}

/// <summary>
/// 1.0 P6, the Graphics operations through the engine (the same <see cref="WindowsConfigurator"/> the levels apply with): fresh readings, the gaming GPU, the conditions read again at the write,
/// journal-first, both-or-neither for the set, exact undo through the maker's writer, recovery. Against the in-memory Windows and a model of the drivers: model validation, not hardware validation.
/// </summary>
public sealed class GraphicsEngineTests
{
    private static WindowsOperation Op(string id) => WindowsCatalog.Full.ById(id)!;

    private static GpuFeatureReading Nvidia(string? state, GpuTarget target = GpuTarget.Gaming, string? reason = null) =>
        new(GpuAvailability.Available, "NVIDIA GeForce RTX 3080", 0, true, null, null, reason is null ? null : "NVIDIA's current global profile is not the Base Profile.", target, null, state, null, reason);

    private static GpuFeatureReading Amd(string? state, bool? supported = true, int? display = null) =>
        new(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, supported, null, null, null, GpuTarget.Gaming, null, state, display);

    private static FakeWindows NvidiaPc(string powerState = "absent")
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) };
        pc.GpuValues["nvidia power-mode"] = Nvidia(powerState);
        pc.GpuValues["nvidia low-latency"] = Nvidia("absent");
        pc.GpuValues["nvidia shader-cache-size"] = Nvidia("predefined:16384");
        pc.GpuValues["nvidia frame-limit"] = Nvidia("absent");
        pc.GpuValues["nvidia vsync"] = Nvidia("user:138888888");
        return pc;
    }

    private static FakeWindows AmdPc()
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId) };
        pc.GpuValues["amd frtc"] = Amd("off");
        pc.GpuValues["amd sam"] = Amd("off");
        pc.GpuValues["amd freesync"] = Amd("off", display: 0);
        return pc;
    }

    private static WindowsOpOutcome Apply(FakeWindows pc, string id, IChangeJournal? journal = null) =>
        HeldBackEngine.Unguarded(pc, pc).Apply([Op(id)], TestContext.Current.CancellationToken, journal ?? new MemoryJournal()).Single();

    private static WindowsOpOutcome Revert(FakeWindows pc, WindowsOpOutcome step) =>
        HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert([step], new MemoryJournal()).Single();

    // NVIDIA, OD-1 and OD-6.

    [Fact]
    public void Prefer_maximum_performance_is_journaled_first_written_by_value_and_undone_exactly()
    {
        var pc = NvidiaPc();
        var engine = HeldBackEngine.Unguarded(pc, pc);
        var whenJournaled = new List<ChangeState>();
        var journal = new MemoryJournal { OnRecord = c => whenJournaled.Add(engine.Check(c)) };

        var outcome = engine.Apply([Op("gpu.nvidia-power-max")], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal([ChangeState.NotMade], whenJournaled);
        var request = Assert.Single(pc.GpuRequests);
        Assert.Equal(new GpuWriteRequest("nvidia", "power-mode", 0, true, 1, null, null), request);
        var change = Assert.Single(outcome.Changes);
        Assert.EndsWith("-gpu-nvidia", change.Path, StringComparison.Ordinal);
        Assert.Equal(("absent", "user:1"), (change.Before, change.After));

        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, outcome).Status);
        Assert.Equal("absent", pc.GpuValues["nvidia power-mode"].State);
    }

    [Fact]
    public void A_value_set_outside_mesura_is_replaced_and_given_back_on_undo()
    {
        var pc = NvidiaPc("user:3"); // PREFER_CONSISTENT_PERFORMANCE from a .nip import (OD-1 = B: the preset overrides it)
        var outcome = Apply(pc, "gpu.nvidia-power-max");
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal("user:3", outcome.Changes.Single().Before);

        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, outcome).Status);
        Assert.Equal("user:3", pc.GpuValues["nvidia power-mode"].State);
    }

    [Fact]
    public void A_value_changed_after_mesura_wrote_it_is_left_alone_by_undo()
    {
        var pc = NvidiaPc();
        var outcome = Apply(pc, "gpu.nvidia-power-max");
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:0"); // a later .nip import
        Assert.Equal(WindowsOpStatus.RevertSkipped, Revert(pc, outcome).Status);
        Assert.Equal("user:0", pc.GpuValues["nvidia power-mode"].State);
    }

    [Fact]
    public void Already_at_the_value_changes_nothing_and_a_predefined_value_is_still_written()
    {
        var pc = NvidiaPc("user:1");
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Apply(pc, "gpu.nvidia-power-max").Status);
        Assert.Empty(pc.GpuRequests);

        // NVIDIA's predefined Unlimited is not Mesura's user value: written, and undo removes Mesura's value again (DrsRules.RestoreFor).
        var outcome = Apply(pc, "gpu.nvidia-shader-cache-unlimited");
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(uint.MaxValue, pc.GpuRequests.Single().Value);
    }

    [Theory]
    [InlineData(GpuTarget.NotGaming, PlanReason.GpuRoleNotGaming)]
    [InlineData(GpuTarget.Unknown, PlanReason.GpuRoleUnknown)]
    public void Nothing_is_written_to_an_nvidia_gpu_games_dont_run_on_or_on_a_guess(GpuTarget target, string reason)
    {
        var pc = NvidiaPc();
        pc.GpuValues["nvidia low-latency"] = Nvidia("absent", target);

        var outcome = Apply(pc, "gpu.nvidia-low-latency-on");

        Assert.Equal(WindowsOpStatus.Inapplicable, outcome.Status);
        Assert.Equal(reason, WindowsEvaluator.Evaluate(Op("gpu.nvidia-low-latency-on"), pc).ReasonCode);
        Assert.Empty(pc.GpuRequests);
    }

    [Fact]
    public void Another_global_profile_than_the_base_profile_writes_nothing()
    {
        var pc = NvidiaPc();
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent", reason: PlanReason.NvidiaGlobalNotBase);
        Assert.Equal(WindowsOpStatus.Inapplicable, Apply(pc, "gpu.nvidia-power-max").Status);
        Assert.Equal(PlanReason.NvidiaGlobalNotBase, WindowsEvaluator.Evaluate(Op("gpu.nvidia-power-max"), pc).ReasonCode);
        Assert.Empty(pc.GpuRequests);
    }

    [Fact]
    public void Unreadable_or_absent_drivers_write_nothing()
    {
        var pc = NvidiaPc();
        pc.GpuValues["nvidia power-mode"] = GpuFeatureReading.None(GpuAvailability.Unreadable, "NVAPI did not start.");
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc, "gpu.nvidia-power-max").Status);
        pc.GpuValues["nvidia power-mode"] = GpuFeatureReading.None(GpuAvailability.NoAdapter);
        Assert.Equal(WindowsOpStatus.Inapplicable, Apply(pc, "gpu.nvidia-power-max").Status);
        pc.GpuValues["nvidia power-mode"] = Nvidia(null) with { Supported = null };
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc, "gpu.nvidia-power-max").Status);
        Assert.Empty(pc.GpuRequests);
    }

    // The variable-refresh set (policy 11, OD-3).

    [Theory]
    [InlineData(144u, 138u)]
    [InlineData(60u, 59u)]
    [InlineData(240u, 224u)]
    public void The_nvidia_set_writes_the_cap_then_vsync_on_for_the_display_read_at_the_write(uint hz, uint cap)
    {
        var pc = NvidiaPc();
        pc.DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId, hz);

        var outcome = Apply(pc, "gpu.nvidia-vrr-set");

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        // 1.0 P7: one transaction (one writer call: one DRS session, one save), the cap first.
        Assert.Equal(
            [new GpuWriteRequest("nvidia", "frame-limit", 0, true, cap, null, hz), new GpuWriteRequest("nvidia", "vsync", 0, true, DrsSettings.VerticalSync.Named["FORCEON"], null, hz)],
            Assert.Single(pc.GpuSets));
        Assert.Equal(2, outcome.Changes.Count);
        Assert.Equal(2, outcome.Changes.Select(c => c.Path).Distinct().Count());
    }

    public static TheoryData<string, string> UnmetConditions => new()
    {
        { "multi", PlanReason.DisplayMulti },
        { "vrr-off", PlanReason.DisplayNotVrr },
        { "hybrid", PlanReason.GpuRoleDisplayMismatch },
        { "below-max", PlanReason.DisplayRefreshBelowMax },
    };

    [Theory]
    [MemberData(nameof(UnmetConditions))]
    public void The_set_is_not_for_a_pc_whose_display_conditions_fail_and_nothing_is_written(string condition, string reason)
    {
        foreach (var (pc, id) in new[] { (NvidiaPc(), "gpu.nvidia-vrr-set"), (AmdPc(), "gpu.amd-frtc-vrr-cap") })
        {
            var vendor = id.Contains("nvidia", StringComparison.Ordinal) ? GpuRoles.NvidiaVendorId : GpuRoles.AmdVendorId;
            var met = SyncFixtures.Met(vendor);
            pc.DisplaySync = condition switch
            {
                "multi" => met with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] },
                "vrr-off" => met with { Vrr = SyncFixtures.Vrr(vendor == GpuRoles.NvidiaVendorId ? "NVIDIA" : "AMD", (@"\\.\DISPLAY1", true, false)) },
                "hybrid" => met with { Roles = SyncFixtures.Hybrid(vendor), Displays = [SyncFixtures.Display(luid: SyncFixtures.OtherLuid)] },
                _ => met with { Displays = [SyncFixtures.Display(60, 144)] },
            };

            var evaluation = WindowsEvaluator.Evaluate(Op(id), pc);
            Assert.Equal(OperationState.Inapplicable, evaluation.State);
            Assert.Equal(reason, evaluation.ReasonCode);
            Assert.Equal(WindowsOpStatus.Inapplicable, Apply(pc, id).Status);
            Assert.Empty(pc.GpuRequests);
        }
    }

    [Fact]
    public void Unread_display_facts_write_nothing()
    {
        var pc = NvidiaPc();
        pc.DisplaySync = null;
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc, "gpu.nvidia-vrr-set").Status);
        Assert.Empty(pc.GpuRequests);
    }

    [Fact]
    public void A_display_change_between_the_plan_and_the_write_stops_the_set_before_anything_is_written()
    {
        // The plan and the operation's own evaluation see one VRR display; just before the write a second display appears. The engine reads the display again for the cap and writes nothing.
        var pc = NvidiaPc();
        pc.GpuReadHook = (n, reading) =>
        {
            // Readings 0-1: the conflict check's evaluation; 2-3: the operation's own evaluation at the start of Apply; 4: the write's fresh reading of the frame limit.
            if (n == 4)
            {
                pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] };
            }

            return reading;
        };

        var outcome = Apply(pc, "gpu.nvidia-vrr-set");

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("conditions don't hold now", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(pc.GpuRequests);
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void A_refused_set_changes_neither_half_and_keeps_no_change()
    {
        // 1.0 P7: the set is one transaction; a refusal of either half saves nothing, so there is nothing to put back and nothing is recorded as made.
        var pc = NvidiaPc();
        pc.GpuValueRefuses.Add("nvidia vsync");

        var outcome = Apply(pc, "gpu.nvidia-vrr-set");

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal("absent", pc.GpuValues["nvidia frame-limit"].State);
        Assert.Equal("user:138888888", pc.GpuValues["nvidia vsync"].State);
        Assert.DoesNotContain(pc.Writes, w => w.StartsWith("gpu undo", StringComparison.Ordinal));
        Assert.Single(pc.GpuSets);
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void Both_halves_are_in_the_journal_before_the_one_write()
    {
        var pc = NvidiaPc();
        var events = new List<string>();
        pc.Events = events;
        var engine = HeldBackEngine.Unguarded(pc, pc);
        var states = new List<ChangeState>();
        var journal = new MemoryJournal { OnRecord = c => { events.Add($"journal {c.Path}"); states.Add(engine.Check(c)); } };

        var outcome = engine.Apply([Op("gpu.nvidia-vrr-set")], TestContext.Current.CancellationToken, journal).Single();

        var ids = outcome.Changes.Select(c => c.Path!).ToList();
        Assert.Equal([$"journal {ids[0]}", $"journal {ids[1]}", $"write {ids[0]}", $"write {ids[1]}"], events);
        Assert.Equal([ChangeState.NotMade, ChangeState.NotMade], states);
    }

    [Fact]
    public void A_run_that_died_at_the_set_is_recovered_with_both_halves_not_made_and_undone_whole_once_in_place()
    {
        var pc = NvidiaPc();
        pc.CrashAtWrite = 1;
        var journal = new MemoryJournal();
        Assert.Throws<SimulatedCrash>(() => Apply(pc, "gpu.nvidia-vrr-set", journal));
        var engine = HeldBackEngine.Unguarded(pc, pc);
        var entries = RunJournal.Parse(journal.Text)!.Entries;
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Equal(ChangeState.NotMade, engine.Check(e.Change)));

        // Had the save gone through before the process died, both are in place and the recovered run undoes both.
        pc.GpuValues["nvidia frame-limit"] = pc.GpuValues["nvidia frame-limit"] with { State = "user:138" };
        pc.GpuValues["nvidia vsync"] = pc.GpuValues["nvidia vsync"] with { State = $"user:{DrsSettings.VerticalSync.Named["FORCEON"]}" };
        Assert.All(entries, e => Assert.Equal(ChangeState.InPlace, engine.Check(e.Change)));
        var run = RunJournal.Recover(RunJournal.Parse(journal.Text)!, engine.Check, null, "2026-12-02T10:00:00.0000000Z", out _);
        Assert.Equal(2, Assert.Single(run!.WindowsSteps).Changes.Count);
    }

    [Fact]
    public void Only_the_half_that_differs_is_written_and_both_already_in_place_is_already_applied()
    {
        var pc = NvidiaPc();
        pc.GpuValues["nvidia frame-limit"] = pc.GpuValues["nvidia frame-limit"] with { State = "user:138" };
        var outcome = Apply(pc, "gpu.nvidia-vrr-set");
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(["vsync"], Assert.Single(pc.GpuSets).Select(r => r.Feature));

        Assert.Equal(WindowsOpStatus.AlreadyApplied, Apply(pc, "gpu.nvidia-vrr-set").Status);
        Assert.Single(pc.GpuSets);
    }

    [Fact]
    public void A_value_another_tool_set_since_is_left_by_the_sets_undo_while_the_other_half_goes_back()
    {
        var pc = NvidiaPc();
        var outcome = Apply(pc, "gpu.nvidia-vrr-set");
        pc.GpuValues["nvidia vsync"] = pc.GpuValues["nvidia vsync"] with { State = "user:1199655232" }; // still Mesura's
        pc.GpuValues["nvidia frame-limit"] = pc.GpuValues["nvidia frame-limit"] with { State = "user:100" }; // a .nip import changed the limit since

        var reverted = Revert(pc, outcome);

        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal("user:100", pc.GpuValues["nvidia frame-limit"].State);       // the later choice stays
        Assert.Equal("user:138888888", pc.GpuValues["nvidia vsync"].State);       // V-Sync back exactly
        Assert.Contains("changed since", reverted.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vsync_write_that_left_something_is_undone_with_the_cap_and_kept_if_it_cant_be()
    {
        var pc = NvidiaPc();
        pc.GpuValueLeavesItChanged.Add("nvidia vsync");

        var outcome = Apply(pc, "gpu.nvidia-vrr-set");

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal("absent", pc.GpuValues["nvidia frame-limit"].State);
        Assert.Equal("user:138888888", pc.GpuValues["nvidia vsync"].State);
    }

    [Fact]
    public void The_set_is_undone_whole_newest_first()
    {
        var pc = NvidiaPc();
        var outcome = Apply(pc, "gpu.nvidia-vrr-set");

        var reverted = Revert(pc, outcome);

        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal("absent", pc.GpuValues["nvidia frame-limit"].State);
        Assert.Equal("user:138888888", pc.GpuValues["nvidia vsync"].State);
        Assert.Equal(outcome.Changes.Select(c => c.Path).Reverse(), pc.Writes.Where(w => w.StartsWith("gpu undo", StringComparison.Ordinal)).Select(w => w["gpu undo ".Length..]));
    }

    // AMD.

    [Fact]
    public void The_amd_frame_rate_target_is_the_cap_under_the_amd_writers_id()
    {
        var pc = AmdPc();
        var outcome = Apply(pc, "gpu.amd-frtc-vrr-cap");

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(new GpuWriteRequest("amd", "frtc", 0, true, 138, null, 144), pc.GpuRequests.Single());
        Assert.EndsWith("-gpu-frameratetarget", outcome.Changes.Single().Path, StringComparison.Ordinal);
        Assert.Equal(("off", "on:138"), (outcome.Changes.Single().Before, outcome.Changes.Single().After));
        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, outcome).Status);
        Assert.Equal("off", pc.GpuValues["amd frtc"].State);
    }

    [Fact]
    public void A_frame_rate_target_the_writer_refuses_because_it_would_turn_anti_lag_off_leaves_nothing()
    {
        // The AMD writer puts the target back when it turns Anti-Lag off (policy 11 §5, AmdP4WriterTests); the engine sees a refusal with nothing left and keeps no change.
        var pc = AmdPc();
        pc.GpuValueRefuses.Add("amd frtc");

        var outcome = Apply(pc, "gpu.amd-frtc-vrr-cap");

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Empty(outcome.Changes);
        Assert.Equal("off", pc.GpuValues["amd frtc"].State);
    }

    [Fact]
    public void Sam_needing_a_restart_is_kept_with_its_undo_and_reported_as_needing_a_restart()
    {
        var pc = AmdPc();
        pc.GpuValueRestartNeeded.Add("amd sam");

        var outcome = Apply(pc, "gpu.amd-sam-on");

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(Activation.Reboot, outcome.Activation);
        Assert.Contains("restarts", outcome.Detail, StringComparison.Ordinal);
        Assert.EndsWith("-gpu-smartaccessmemory", outcome.Changes.Single().Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Freesync_is_written_for_the_one_display_the_gaming_gpu_drives()
    {
        var pc = AmdPc();
        pc.GpuValues["amd freesync"] = Amd("off", display: 2);

        Assert.Equal(WindowsOpStatus.Applied, Apply(pc, "gpu.amd-freesync-on").Status);
        Assert.Equal(2, pc.GpuRequests.Single().DisplayIndex);

        var two = AmdPc();
        two.DisplaySync = two.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] };
        Assert.Equal(WindowsOpStatus.Inapplicable, Apply(two, "gpu.amd-freesync-on").Status);
        Assert.Empty(two.GpuRequests);
    }

    // Trust, recovery and the levels.

    [Fact]
    public void An_nvidia_record_is_never_undone_through_another_makers_id_or_another_setting()
    {
        var op = Op("gpu.nvidia-power-max");
        var genuine = new RecordedChange(ChangeKind.GpuFeature, "x", null, "20261127T0130001234567Z-gpu-nvidia", "nvidia power-mode", null, "absent", "user:1");
        Assert.True(op.Declares(genuine));
        Assert.False(op.Declares(genuine with { Path = "20261127T0130001234567Z-gpu-antilag" }));
        Assert.False(op.Declares(genuine with { Name = "nvidia vsync" }));
        Assert.False(Op("gpu.amd-sam-on").Declares(genuine with { Name = "amd sam" }));
    }

    [Fact]
    public void A_run_that_died_at_the_write_is_recovered_as_not_made_and_one_after_it_as_in_place()
    {
        var pc = NvidiaPc();
        pc.CrashAtWrite = 1;
        var journal = new MemoryJournal();
        Assert.Throws<SimulatedCrash>(() => Apply(pc, "gpu.nvidia-power-max", journal));
        var entry = Assert.Single(RunJournal.Parse(journal.Text)!.Entries);
        var engine = HeldBackEngine.Unguarded(pc, pc);
        Assert.Equal(ChangeState.NotMade, engine.Check(entry.Change));

        pc.GpuValues["nvidia power-mode"] = Nvidia("user:1");
        Assert.Equal(ChangeState.InPlace, engine.Check(entry.Change));
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:0");
        Assert.Equal(ChangeState.Other, engine.Check(entry.Change));
    }

    private static HardwareProfile Hardware(GpuMaker gpu) => new(
        new WindowsPlatform(26100, "Professional", "24H2", true), DeviceForm.Desktop, new PowerPlatform(false, false, true),
        new CpuProfile("Intel Core", CpuMaker.Intel, 8, 16, false), 32UL << 30,
        [new GpuProfile("Test GPU", gpu, gpu == GpuMaker.Amd ? 0x1002 : 0x10DE, 1, "1.0", false)],
        [new DiskProfile("NVMe", StorageClass.Nvme, 1, true, Mesura.Core.Raw.BusKind.Nvme)],
        [new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true)]);

    [Fact]
    public void Maximum_plans_the_nvidia_operations_on_an_nvidia_pc_and_leaves_amd_out_with_reasons()
    {
        var pc = NvidiaPc();
        pc.Registry[@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings"] = (RegistryKind.String, "AutoHDREnable=1;");
        var plan = ProfilePlanner.Plan(OptimizationProfiles.Full.ById("maximum-performance")!, WindowsCatalog.Full, Hardware(GpuMaker.Nvidia), pc,
            id => WindowsCatalog.Full.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);

        foreach (var id in new[] { "gpu.nvidia-power-max", "gpu.nvidia-low-latency-on", "gpu.nvidia-shader-cache-unlimited", "gpu.nvidia-vrr-set", "display.windows-vrr-on" })
        {
            Assert.True(plan.Entry(id)!.Included, id);
        }

        Assert.All(new[] { "gpu.amd-freesync-on", "gpu.amd-sam-on", "gpu.amd-frtc-vrr-cap" }, id =>
        {
            Assert.False(plan.Entry(id)!.Included);
            Assert.Equal(EntryState.Unsupported, plan.Entry(id)!.State);
        });

        // Applying the plan's operations writes no AMD setting, no image-quality setting and Auto HDR stays as it was.
        var outcomes = HeldBackEngine.Unguarded(pc, pc).Apply(plan.OperationIds.Where(id => id.StartsWith("gpu.", StringComparison.Ordinal) || id.StartsWith("display.", StringComparison.Ordinal))
            .Select(id => WindowsCatalog.Full.ById(id)!), TestContext.Current.CancellationToken, new MemoryJournal());
        Assert.All(outcomes, o => Assert.Equal(WindowsOpStatus.Applied, o.Status));
        Assert.All(pc.GpuRequests, r => Assert.Equal("nvidia", r.Vendor));
        Assert.Contains("AutoHDREnable=1;", pc.Registry[@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings"].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Reference_changes_no_driver_setting()
    {
        var pc = NvidiaPc();
        // 1.0 F0 (F4-01): the switch is planned where it is explicitly off; with no entry on a build whose default isn't known it can't be told (TokenDefaultTests).
        pc.Registry[@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings"] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        var plan = ProfilePlanner.Plan(OptimizationProfiles.Full.ById("recommended-gaming")!, WindowsCatalog.Full, Hardware(GpuMaker.Nvidia), pc,
            id => WindowsCatalog.Full.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);
        Assert.DoesNotContain(plan.OperationIds, id => WindowsCatalog.Full.ById(id)!.GpuSettings.Count > 0);
        Assert.Contains("display.windowed-optimizations-on", plan.OperationIds);
    }

    [Fact]
    public void The_maximum_set_is_left_out_of_a_multi_display_plan_with_its_reason()
    {
        var pc = NvidiaPc();
        pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] };
        var plan = ProfilePlanner.Plan(OptimizationProfiles.Full.ById("maximum-performance")!, WindowsCatalog.Full, Hardware(GpuMaker.Nvidia), pc,
            id => WindowsCatalog.Full.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);

        var set = plan.Entry("gpu.nvidia-vrr-set")!;
        Assert.False(set.Included);
        Assert.Equal(PlanReason.DisplayMulti, set.Reason);
        Assert.True(plan.Entry("gpu.nvidia-power-max")!.Included); // OD-6 entries don't depend on the display
    }
}
