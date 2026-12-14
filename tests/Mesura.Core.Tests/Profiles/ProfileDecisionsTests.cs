using Mesura.Core.Hardware;
using Mesura.Core.Profiles;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Profiles;

/// <summary>
/// The owner's final decisions on the composition of the 0.6.0 profiles (2026-11-04), pinned: original AMD Anti-Lag in Maximum performance only and only for a Radeon that offers it; hardware-accelerated
/// GPU scheduling offered unticked (no confirmed gain); the five per-maker network adapter presets in both profiles, each chosen by the adapter actually found. Nothing is applied to a real PC here: the
/// Windows and the adapters are stand-ins, the adapters built from real driver keyword lists.
/// </summary>
public sealed class ProfileDecisionsTests
{
    private const string RealtekGuid = "{A1000000-0000-0000-0000-000000000001}";
    private const string IntelWifiGuid = "{B1000000-0000-0000-0000-000000000001}";

    private static readonly WindowsCatalog Catalog = WindowsCatalog.Default;
    private static readonly OptimizationProfiles Profiles = OptimizationProfiles.Default;
    private static readonly string[] OffOn = ["Disabled", "Enabled"];

    private static readonly string[] NetworkPresets =
        ["network.preset-realtek-ethernet", "network.preset-intel-ethernet", "network.preset-killer-ethernet", "network.preset-intel-wifi", "network.preset-realtek-wifi"];

    private static OptimizationProfile Maximum => Profiles.ById("maximum-performance")!;

    private static OptimizationProfile Reference => Profiles.ById("recommended-gaming")!;

    // F5-02 (owner decision D1): Anti-Lag is held back until HW-A1 passes for this version's write. The decided composition of the levels (the target) is in the full catalog and
    // profiles; the shipped ones (Catalog, Profiles above) leave it out. The Anti-Lag tests below plan the target, with a model of the driver; the shipped writer refuses (Setup tests).
    private static readonly WindowsCatalog TargetCatalog = WindowsCatalog.Full;

    private static OptimizationProfile MaximumTarget => OptimizationProfiles.Full.ById("maximum-performance")!;

    private static OptimizationProfile ReferenceTarget => OptimizationProfiles.Full.ById("recommended-gaming")!;

    private static PlanningContext TargetContext(HardwareProfile hardware, FakeWindows pc) => PlanningContext.Reading(TargetCatalog, hardware, pc) with { Profiles = OptimizationProfiles.Full };

    private static ProfilePlan PlanTarget(OptimizationProfile profile, FakeWindows pc, HardwareProfile hardware) =>
        ProfilePlanner.Plan(profile, TargetCatalog, hardware, pc, id => TargetCatalog.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);

    // ---- stand-ins -------------------------------------------------------------------------------------------------------------------------------------------

    private static AdapterPropertyReading Enum(string keyword, string current, string[] registry, string[] display) =>
        new(keyword, keyword, current, display[Array.IndexOf(registry, current)], registry, display);

    private static Dictionary<string, AdapterPropertyReading> Props(params AdapterPropertyReading[] items) => items.ToDictionary(p => p.Keyword, StringComparer.OrdinalIgnoreCase);

    private static AdapterReading RealtekEthernet() => new(RealtekGuid, "Ethernet", "Realtek Gaming 2.5GbE Family Controller", "Realtek", 0x10EC, "1.0", "2025-01-01", AdapterKind.Ethernet, true, true,
        Props(Enum("EnableGreenEthernet", "1", ["0", "1"], OffOn), Enum("*EEE", "1", ["0", "1"], OffOn), Enum("*InterruptModeration", "1", ["0", "1"], OffOn),
            new("*ReceiveBuffers", "Receive Buffers", "256", "256", [], [], 32, 512, 1)),
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), true);

    private static AdapterReading IntelWifi() => new(IntelWifiGuid, "Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", "Intel", 0x8086, "24.70.0.3", "2026-07-29", AdapterKind.WiFi, true, true,
        Props(Enum("MIMOPowerSaveMode", "0", ["0", "1", "2", "3"], ["Auto SMPS", "Static SMPS", "Dynamic SMPS", "No SMPS"]),
            Enum("RoamAggressiveness", "2", ["0", "1", "2", "3", "4"], ["1. Lowest", "2. Medium-Low", "3. Medium", "4. Medium-High", "5. Highest"]),
            Enum("RoamingPreferredBandType", "0", ["0", "1", "2"], ["1. No Preference", "2. Prefer 2.4GHz band", "3. Prefer 5GHz band"])),
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), null);

    private static AdapterReading IntelEthernetWithoutTheKeywords() => new("{A2000000-0000-0000-0000-000000000002}", "Ethernet 2", "Intel(R) Ethernet Controller I225-V", "Intel", 0x8086, "1.0", "2025-01-01",
        AdapterKind.Ethernet, true, true, Props(Enum("*SpeedDuplex", "0", ["0", "6"], ["Auto Negotiation", "1.0 Gbps Full Duplex"])),
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), null);

    private static GpuFeatureReading Radeon(bool enabled, int? level = 0) => new(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, enabled, level, null, GpuTarget.Gaming);

    private static HardwareProfile Hardware(GpuMaker gpu, params NetworkProfile[] network) => new(
        new WindowsPlatform(26100, "Professional", "24H2", true), DeviceForm.Desktop, new PowerPlatform(false, false, true),
        new CpuProfile("Test CPU", CpuMaker.Amd, 8, 16, false), 32UL << 30,
        [new GpuProfile("Test GPU", gpu, gpu == GpuMaker.Amd ? 0x1002 : 0x10DE, 1, "1.0", false)], [], network);

    private static ProfilePlan Plan(OptimizationProfile profile, FakeWindows pc, HardwareProfile hardware) =>
        ProfilePlanner.Plan(profile, Catalog, hardware, pc, id => Catalog.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);

    private static FakeWindows Pc(GpuFeatureReading? gpu = null, params AdapterReading[] adapters) => new() { Gpu = gpu, Adapters = [.. adapters], PolicyEdition = true, PhysicalMemoryBytes = 32UL << 30 };

    // ---- the composition -------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_profile_ids_and_the_planner_are_unchanged_and_the_two_levels_are_composed_as_decided()
    {
        Assert.Equal(["recommended-gaming", "maximum-performance"], Profiles.Profiles.Select(p => p.Id));

        // AMD Anti-Lag: Maximum performance only, a default entry, for a Radeon: the target composition (the full catalog). F5-02 (owner decision D1): it is held back until HW-A1 passes
        // for this version's write, so the level this build ships has no Anti-Lag entry and its preset does not name it.
        Assert.DoesNotContain(Maximum.Entries, e => e.OperationId == "gpu.amd-anti-lag-on");
        Assert.DoesNotContain("gpu.amd-anti-lag-on", Catalog.PresetById("maximum-performance")!.OperationIds);
        Assert.Contains("gpu.amd-anti-lag-on", TargetCatalog.PresetById("maximum-performance")!.OperationIds);
        Assert.DoesNotContain(ReferenceTarget.Entries, e => e.OperationId == "gpu.amd-anti-lag-on");
        var antiLag = MaximumTarget.Entries.Single(e => e.OperationId == "gpu.amd-anti-lag-on");
        Assert.Equal(EntryRole.Default, antiLag.Role);
        Assert.Equal("amd", antiLag.When!.Gpu);
        Assert.True(antiLag.SideEffects, "the driver turns Chill off while it is on: the entry shows its cost");
        Assert.DoesNotContain(Reference.Entries, e => e.OperationId == "gpu.amd-anti-lag-on");

        // Hardware-accelerated GPU scheduling: offered unticked, never applied with a profile, and not in Reference at all.
        var hags = Maximum.Entries.Single(e => e.OperationId == "gpu.hardware-scheduling-on");
        Assert.Equal(EntryRole.Optional, hags.Role);
        Assert.DoesNotContain(Reference.Entries, e => e.OperationId == "gpu.hardware-scheduling-on");
        Assert.DoesNotContain("gpu.hardware-scheduling-on", Maximum.DefaultIds);
        Assert.DoesNotContain("gpu.hardware-scheduling-on", Catalog.PresetById("maximum-performance")!.OperationIds);
        Assert.Contains("gpu.hardware-scheduling-on", Catalog.PresetById("maximum-performance")!.OptionalIds);

        // The five network presets: default entries in both profiles, each for the kind of adapter it is for.
        foreach (var profile in new[] { Reference, Maximum })
        {
            foreach (var id in NetworkPresets)
            {
                var entry = profile.Entries.Single(e => e.OperationId == id);
                Assert.Equal(EntryRole.Default, entry.Role);
                Assert.Equal("network", entry.GroupId);
                Assert.True(entry.SideEffects, $"{id}: the adapter restarts and power saving is given up: the entry shows its cost");
                Assert.Equal(id.EndsWith("wifi", StringComparison.Ordinal) ? "wifi" : "ethernet", entry.When!.Network);
            }
        }
    }

    [Fact]
    public void The_catalog_presets_of_both_levels_list_what_the_profiles_apply_and_offer()
    {
        foreach (var profile in new[] { Reference, Maximum })
        {
            var preset = Catalog.PresetById(profile.Id)!;
            Assert.Equal(profile.DefaultIds.Order(), preset.OperationIds.Order());
            Assert.Equal(profile.OptionalIds.Order(), preset.OptionalIds.Order());
        }
    }

    [Fact]
    public void A_default_entry_is_never_community_only_and_nothing_here_claims_a_speed_gain()
    {
        foreach (var id in NetworkPresets.Append("gpu.amd-anti-lag-on"))
        {
            var op = TargetCatalog.ById(id)!;
            Assert.True(op.Basis is ValueBasis.Documented or ValueBasis.Verified or ValueBasis.MakerDocumented, $"{id} is {op.Basis}");
            Assert.Equal(OperationBenefit.Unverified, op.Evidence);   // no measurement exists, so none is claimed
            Assert.DoesNotContain("faster", op.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("boost your", op.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("No gain is claimed", MaximumTarget.Entries.Single(e => e.OperationId == id).Why, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_saved_setup_profile_that_names_the_two_levels_or_the_new_operations_still_loads_and_resolves_for_this_pc()
    {
        // The Profiles page keeps files that name presets and operations by id; the ids of the levels did not change and the new operations are ordinary ids.
        const string json = """
            { "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "saved with 0.5.5", "description": "",
              "windowsPresets": [ "recommended-gaming", "maximum-performance" ],
              "windows": [ "gpu.hardware-scheduling-on", "gpu.amd-anti-lag-on", "network.preset-intel-wifi" ] }
            """;

        // F5-02 (owner decision D1): read with the catalog this build ships, the held-back Anti-Lag is kept aside (shown as held back, never applied); the rest resolves as before.
        var shipped = Mesura.Core.Setup.SetupProfile.Parse(json, Mesura.Core.Apps.AppCatalog.Default, Catalog);
        Assert.Equal(["gpu.amd-anti-lag-on"], shipped.HeldBackWindows);
        Assert.DoesNotContain("gpu.amd-anti-lag-on", shipped.Windows);
        var shippedResolution = shipped.ResolveWindows(PlanningContext.Reading(Catalog, Hardware(GpuMaker.Amd, new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true)),
            Pc(Radeon(false), RealtekEthernet())));
        Assert.DoesNotContain(shippedResolution.Operations, o => o.Id == "gpu.amd-anti-lag-on");
        Assert.Contains(shippedResolution.Operations, o => o.Id == "network.preset-realtek-ethernet");

        // The target composition (the full catalog, as with the AMD switch on): the file resolves as it did before D1.
        var profile = Mesura.Core.Setup.SetupProfile.Parse(json, Mesura.Core.Apps.AppCatalog.Default, TargetCatalog);
        Assert.Equal(["recommended-gaming", "maximum-performance"], profile.WindowsPresets);
        Assert.Empty(profile.HeldBackWindows);

        // 0.9 (owner, 2026-11-25; until then a preset's whole list was applied and a single operation always as named, decision O1 of 2026-11-03): on a Radeon
        // desktop with a Realtek Ethernet card and no Wi-Fi adapter, the setup resolves to Maximum as planned for this PC.
        var pc = Pc(Radeon(false), RealtekEthernet());
        var hardware = Hardware(GpuMaker.Amd, new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true));
        var resolution = profile.ResolveWindows(TargetContext(hardware, pc));
        var resolved = resolution.Operations.Select(o => o.Id).ToList();

        Assert.Equal(["recommended-gaming"], resolution.SetAside);                 // both levels named: Maximum, which holds all of Reference but its plan
        Assert.Equal([MaximumId], resolution.Levels.Select(l => l.Profile.Id));
        Assert.Contains("power.mesura-maximum-plan", resolved);
        Assert.DoesNotContain("power.mesura-balanced-plan", resolved);            // never two plans in one run
        Assert.Contains("network.preset-realtek-ethernet", resolved);             // planned: this PC has that adapter
        Assert.DoesNotContain("network.preset-intel-ethernet", resolved);         // planned out: another maker's adapter
        Assert.Contains("gpu.amd-anti-lag-on", resolved);                         // named on its own; its level condition (a Radeon) holds
        Assert.Contains("gpu.hardware-scheduling-on", resolved);                  // named on its own (an optional entry the PC had ticked); its condition holds
        Assert.DoesNotContain("network.preset-intel-wifi", resolved);             // named on its own, but the level keeps it for a Wi-Fi adapter, and this PC has none
        var skipped = Assert.Single(resolution.Skipped);
        Assert.Equal(("network.preset-intel-wifi", EntryState.Unsupported, "hardware.network.wifi"), (skipped.OperationId, skipped.State, skipped.Reason));
        Assert.Equal(resolved.Count, resolved.Distinct().Count());

        // On an NVIDIA PC the named Anti-Lag entry is left out too, with its reason.
        var nvidia = profile.ResolveWindows(TargetContext(Hardware(GpuMaker.Nvidia, new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true)), Pc(null, RealtekEthernet())));
        Assert.DoesNotContain(nvidia.Operations, o => o.Id == "gpu.amd-anti-lag-on");
        Assert.Contains(nvidia.Skipped, e => e.OperationId == "gpu.amd-anti-lag-on" && e.Reason == "hardware.gpu.amd");
    }

    private const string MaximumId = "maximum-performance";

    // ---- the network presets are chosen by the adapter found -------------------------------------------------------------------------------------------------

    [Fact]
    public void A_pc_with_a_realtek_ethernet_card_gets_only_the_realtek_preset_in_both_profiles_and_the_others_say_why_not()
    {
        var pc = Pc(null, RealtekEthernet());
        var hardware = Hardware(GpuMaker.Nvidia, new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true));

        foreach (var profile in new[] { Reference, Maximum })
        {
            var plan = Plan(profile, pc, hardware);

            Assert.Equal(EntryState.ToApply, plan.Entry("network.preset-realtek-ethernet")!.State);
            Assert.True(plan.Entry("network.preset-realtek-ethernet")!.Included);
            Assert.Equal(["network.preset-realtek-ethernet"], plan.OperationIds.Where(id => id.StartsWith("network.preset-", StringComparison.Ordinal)));

            var intel = plan.Entry("network.preset-intel-ethernet")!;
            Assert.Equal(EntryState.Unsupported, intel.State);
            // An Ethernet adapter is there, from another maker: that is neither "no port" nor "absent" (0.7).
            Assert.Equal(PlanReason.AdapterMakerPrefix + "ethernet", intel.Reason);
            Assert.Contains("ethernet adapter is from Realtek, not Intel", intel.Detail, StringComparison.Ordinal);
            Assert.Equal(EntryState.Unsupported, plan.Entry("network.preset-killer-ethernet")!.State);

            // The Wi-Fi presets are not for a PC with no Wi-Fi adapter.
            Assert.Equal("hardware.network.wifi", plan.Entry("network.preset-intel-wifi")!.Reason);
            Assert.Equal("hardware.network.wifi", plan.Entry("network.preset-realtek-wifi")!.Reason);
        }
    }

    [Fact]
    public void A_laptop_with_intel_wifi_gets_the_intel_wifi_preset_and_no_ethernet_or_realtek_one()
    {
        var pc = Pc(null, IntelWifi());
        var hardware = Hardware(GpuMaker.Nvidia, new NetworkProfile("Wi-Fi", AdapterKind.WiFi, "Intel", true));
        var plan = Plan(Maximum, pc, hardware);

        Assert.Equal(["network.preset-intel-wifi"], plan.OperationIds.Where(id => id.StartsWith("network.preset-", StringComparison.Ordinal)));
        Assert.Equal(PlanReason.AdapterMakerPrefix + "wifi", plan.Entry("network.preset-realtek-wifi")!.Reason);
        Assert.Equal("hardware.network.ethernet", plan.Entry("network.preset-realtek-ethernet")!.Reason);
        Assert.Equal("hardware.network.ethernet", plan.Entry("network.preset-intel-ethernet")!.Reason);
    }

    [Fact]
    public void A_card_of_the_right_maker_whose_driver_declares_none_of_the_settings_is_left_alone_with_the_reason()
    {
        var pc = Pc(null, IntelEthernetWithoutTheKeywords());
        var plan = Plan(Reference, pc, Hardware(GpuMaker.Nvidia, new NetworkProfile("Ethernet 2", AdapterKind.Ethernet, "Intel", true)));

        var entry = plan.Entry("network.preset-intel-ethernet")!;
        Assert.Equal(EntryState.Unsupported, entry.State);
        Assert.Contains("offers none of these settings", entry.Detail, StringComparison.Ordinal);
        Assert.Equal(PlanReason.AdapterDriver, entry.Reason);   // the driver says no: "not supported", not "absent"
        Assert.True(PlanReason.MeansUnsupported(entry.Reason));
        Assert.DoesNotContain(entry.OperationId, plan.OperationIds);
    }

    [Fact]
    public void An_unread_adapter_list_leaves_the_presets_alone_instead_of_writing_blind()
    {
        var pc = Pc(null);
        pc.Adapters = null;   // the adapters could not be read
        var plan = Plan(Maximum, pc, Hardware(GpuMaker.Nvidia, new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true)));

        Assert.Equal(EntryState.CantTell, plan.Entry("network.preset-realtek-ethernet")!.State);
        Assert.DoesNotContain(plan.OperationIds, id => id.StartsWith("network.preset-", StringComparison.Ordinal));
    }

    // ---- why a network preset is not here: four different true statements (0.7) ------------------------------------------------------------------------------

    private static OperationEvaluation Evaluate(string id, FakeWindows pc) => WindowsEvaluator.Evaluate(Catalog.ById(id)!, pc);

    [Fact]
    public void A_pc_with_no_ethernet_adapter_at_all_says_there_is_no_port_not_that_the_maker_is_wrong()
    {
        var pc = Pc(null, IntelWifi());
        var evaluation = Evaluate("network.preset-realtek-ethernet", pc);

        Assert.Equal(OperationState.Inapplicable, evaluation.State);
        Assert.Equal(PlanReason.AdapterNonePrefix + "ethernet", evaluation.ReasonCode);
        Assert.Equal(PlanReason.AdapterNonePrefix + "ethernet", ProfilePlanner.InapplicableCode(evaluation, pc));
        Assert.Contains("no physical ethernet network adapter", evaluation.Reason, StringComparison.Ordinal);
        Assert.False(PlanReason.MeansUnsupported(evaluation.ReasonCode));
    }

    [Fact]
    public void An_adapter_of_another_maker_is_told_apart_from_no_adapter_and_names_both_makers()
    {
        var pc = Pc(null, RealtekEthernet());
        var evaluation = Evaluate("network.preset-intel-ethernet", pc);

        Assert.Equal(PlanReason.AdapterMakerPrefix + "ethernet", evaluation.ReasonCode);
        Assert.Contains("Realtek", evaluation.Reason, StringComparison.Ordinal);
        Assert.Contains("Intel", evaluation.Reason, StringComparison.Ordinal);
        Assert.False(PlanReason.MeansUnsupported(evaluation.ReasonCode));   // not for this PC, nothing is wrong with the hardware
    }

    [Fact]
    public void A_driver_that_offers_none_of_the_settings_is_unsupported_and_is_not_called_absent()
    {
        var pc = Pc(null, IntelEthernetWithoutTheKeywords());
        var evaluation = Evaluate("network.preset-intel-ethernet", pc);

        Assert.Equal(PlanReason.AdapterDriver, evaluation.ReasonCode);
        Assert.True(PlanReason.MeansUnsupported(evaluation.ReasonCode));
        Assert.NotEqual(PlanReason.Absent, ProfilePlanner.InapplicableCode(evaluation, pc));
    }

    [Fact]
    public void An_unreadable_adapter_list_is_not_a_reason_it_is_unknown()
    {
        var pc = Pc(null);
        pc.Adapters = null;
        var evaluation = Evaluate("network.preset-realtek-ethernet", pc);

        Assert.Equal(OperationState.Unknown, evaluation.State);
        Assert.Null(evaluation.ReasonCode);
    }

    [Theory]
    [InlineData("adapter-none.ethernet", "Reason.NoAdapter.ethernet")]
    [InlineData("adapter-none.wifi", "Reason.NoAdapter.wifi")]
    [InlineData("adapter-none.any", "Reason.NoAdapter.any")]
    [InlineData("adapter-maker.ethernet", "Reason.OtherMaker.ethernet")]
    [InlineData("adapter-maker.wifi", "Reason.OtherMaker.wifi")]
    [InlineData("adapter-driver", "Reason.AdapterDriver")]
    [InlineData("gpu-none", "Reason.NoGpu")]
    [InlineData("gpu-driver", "Reason.GpuDriver")]
    public void Every_adapter_and_graphics_code_has_its_own_words(string code, string key)
    {
        Assert.Equal(key, PlanReason.AdapterReasonKey(code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("absent")]
    [InlineData("build")]
    [InlineData("effect-unsupported")]
    public void The_other_codes_keep_the_words_they_had(string? code)
    {
        Assert.Null(PlanReason.AdapterReasonKey(code));
    }

    // ---- Anti-Lag is chosen by the GPU found ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void On_a_radeon_that_offers_it_Anti_Lag_is_planned_in_Maximum_and_not_in_Reference()
    {
        var pc = Pc(Radeon(false));
        var hardware = Hardware(GpuMaker.Amd);

        Assert.Contains("gpu.amd-anti-lag-on", PlanTarget(MaximumTarget, pc, hardware).OperationIds);
        Assert.DoesNotContain("gpu.amd-anti-lag-on", PlanTarget(ReferenceTarget, pc, hardware).OperationIds);
        Assert.Null(PlanTarget(ReferenceTarget, pc, hardware).Entry("gpu.amd-anti-lag-on"));
    }

    [Fact]
    public void Anti_Lag_is_left_alone_when_it_is_already_on_when_Next_is_selected_when_the_card_is_not_a_radeon_and_when_the_driver_cannot_be_asked()
    {
        var radeon = Hardware(GpuMaker.Amd);

        Assert.Equal(EntryState.Applied, PlanTarget(MaximumTarget, Pc(Radeon(true)), radeon).Entry("gpu.amd-anti-lag-on")!.State);

        var next = PlanTarget(MaximumTarget, Pc(Radeon(false, level: 1)), radeon).Entry("gpu.amd-anti-lag-on")!;
        Assert.Equal(EntryState.CantTell, next.State);
        Assert.Equal(PlanReason.Blocked, next.Reason);
        Assert.Contains("Anti-Lag Next", next.Detail, StringComparison.Ordinal);

        var nvidia = PlanTarget(MaximumTarget, Pc(GpuFeatureReading.None(GpuAvailability.NoAdapter)), Hardware(GpuMaker.Nvidia)).Entry("gpu.amd-anti-lag-on")!;
        Assert.Equal(EntryState.Unsupported, nvidia.State);
        Assert.Equal("hardware.gpu.amd", nvidia.Reason);

        Assert.Equal(EntryState.CantTell, PlanTarget(MaximumTarget, Pc(GpuFeatureReading.None(GpuAvailability.Unreadable)), radeon).Entry("gpu.amd-anti-lag-on")!.State);
        Assert.Equal(EntryState.Unsupported, PlanTarget(MaximumTarget, Pc(Radeon(false) with { Supported = false }), radeon).Entry("gpu.amd-anti-lag-on")!.State);
    }

    /// <summary>
    /// 1.0 P1, G-01 (field PC 2026-11-06, ASUS ROG G513IM: Radeon iGPU + RTX 3060 Laptop): 0.9 planned Maximum's Anti-Lag there as "can't tell, unread". It is now "not for this PC" because games
    /// run on the NVIDIA card, "not for this PC" when the gaming adapter can't be established, and, on a gaming Radeon whose driver gives no level, "can't tell" with its own reason. The hardware
    /// condition (gpu: amd) still holds on such a hybrid: the role decides. Models only; the real laptop is HW-R2.
    /// </summary>
    [Fact]
    public void G01_Anti_Lag_on_a_hybrid_whose_games_run_on_nvidia_is_not_for_this_pc_with_the_role_reason_and_an_unread_level_has_its_own()
    {
        var hybrid = new HardwareProfile(
            new WindowsPlatform(26100, "Professional", "24H2", true), DeviceForm.Portable, new PowerPlatform(true, false, true),
            new CpuProfile("AMD Ryzen 7 4800H", CpuMaker.Amd, 8, 16, false), 16UL << 30,
            [new GpuProfile("AMD Radeon(TM) Graphics", GpuMaker.Amd, 0x1002, 0x1636, "31.0.21921.1000", true), new GpuProfile("NVIDIA GeForce RTX 3060 Laptop GPU", GpuMaker.Nvidia, 0x10DE, 0x2560, "32.0.15.6094", false)],
            [], []);
        var igpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon(TM) Graphics", 0, true, true, null, null, GpuTarget.NotGaming, "Games here run on NVIDIA GeForce RTX 3060 Laptop GPU.");

        var notGaming = PlanTarget(MaximumTarget, Pc(igpu), hybrid).Entry("gpu.amd-anti-lag-on")!;
        Assert.Equal(EntryState.Unsupported, notGaming.State);
        Assert.Equal(PlanReason.GpuRoleNotGaming, notGaming.Reason);
        Assert.NotEqual(PlanReason.Unread, notGaming.Reason);
        Assert.False(notGaming.Included);
        Assert.DoesNotContain("gpu.amd-anti-lag-on", PlanTarget(MaximumTarget, Pc(igpu), hybrid).OperationIds);

        var unknown = PlanTarget(MaximumTarget, Pc(igpu with { Target = GpuTarget.Unknown }), hybrid).Entry("gpu.amd-anti-lag-on")!;
        Assert.Equal(EntryState.Unsupported, unknown.State);
        Assert.Equal(PlanReason.GpuRoleUnknown, unknown.Reason);

        var radeon = Hardware(GpuMaker.Amd);
        var levelUnread = PlanTarget(MaximumTarget, Pc(Radeon(false, level: null)), radeon).Entry("gpu.amd-anti-lag-on")!;
        Assert.Equal(EntryState.CantTell, levelUnread.State);
        Assert.Equal(PlanReason.GpuLevelUnreadable, levelUnread.Reason);

        // The single Radeon desktop the owner validated in 0.6 keeps its plan.
        Assert.Contains("gpu.amd-anti-lag-on", PlanTarget(MaximumTarget, Pc(Radeon(false)), radeon).OperationIds);
    }

    [Fact]
    public void The_new_gpu_reasons_are_said_as_not_for_this_pc_and_can_be_worded()
    {
        Assert.False(PlanReason.MeansUnsupported(PlanReason.GpuRoleNotGaming));
        Assert.False(PlanReason.MeansUnsupported(PlanReason.GpuRoleUnknown));
        Assert.Equal("Reason.GpuNotGaming", PlanReason.AdapterReasonKey(PlanReason.GpuRoleNotGaming));
        Assert.Equal("Reason.GpuRoleUnknown", PlanReason.AdapterReasonKey(PlanReason.GpuRoleUnknown));
        Assert.Equal("Reason.GpuLevelUnreadable", PlanReason.AdapterReasonKey(PlanReason.GpuLevelUnreadable));
    }

    // ---- GPU scheduling is offered, not applied ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Hardware_accelerated_gpu_scheduling_is_offered_unticked_and_applied_only_when_the_user_ticks_it()
    {
        var pc = Pc(null);
        pc.Registry[@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode"] = (RegistryKind.DWord, "1");
        var hardware = Hardware(GpuMaker.Nvidia);

        var untouched = Plan(Maximum, pc, hardware);
        Assert.DoesNotContain("gpu.hardware-scheduling-on", untouched.OperationIds);

        var ticked = ProfilePlanner.Plan(Maximum, Catalog, hardware, pc, id => Catalog.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null, null,
            new ProfileChoices(new HashSet<string>(), new Dictionary<string, bool> { ["gpu.hardware-scheduling-on"] = true }));
        var entry = ticked.Entry("gpu.hardware-scheduling-on")!;
        Assert.True(entry.Included == (entry.State == EntryState.ToApply), "ticking applies it exactly where it can apply");
    }

    // ---- the two together go through the real engine and undo ---------------------------------------------------------------------------------------------------

    [Fact]
    public void The_network_preset_and_Anti_Lag_of_a_plan_apply_through_the_engine_read_back_and_undo_to_the_exact_start()
    {
        var pc = Pc(Radeon(false), RealtekEthernet());
        var hardware = Hardware(GpuMaker.Amd, new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true));
        var ops = PlanTarget(MaximumTarget, pc, hardware).OperationIds.Where(id => id.StartsWith("network.preset-", StringComparison.Ordinal) || id == "gpu.amd-anti-lag-on").Select(id => TargetCatalog.ById(id)!).ToList();
        Assert.Equal(2, ops.Count);
        var before = pc.Adapters![0];

        var configurator = HeldBackEngine.Unguarded(pc, pc);
        var applied = configurator.Apply(ops, TestContext.Current.CancellationToken);

        Assert.All(applied, o => Assert.Equal(WindowsOpStatus.Applied, o.Status));
        Assert.True(pc.Gpu!.Enabled);
        Assert.Equal("0", pc.Adapters![0].Properties["*InterruptModeration"].RegistryValue);
        Assert.All(pc.Writes.Where(w => w.StartsWith("adapter", StringComparison.Ordinal)), w => Assert.Contains(RealtekGuid, w, StringComparison.Ordinal));

        var reverted = configurator.Revert(applied);

        Assert.All(reverted, o => Assert.Equal(WindowsOpStatus.Reverted, o.Status));
        Assert.False(pc.Gpu!.Enabled);
        Assert.Equal(before.Properties.ToDictionary(p => p.Key, p => p.Value.RegistryValue), pc.Adapters![0].Properties.ToDictionary(p => p.Key, p => p.Value.RegistryValue));
        Assert.Equal(before.AllowTurnOff, pc.Adapters![0].AllowTurnOff);
    }
}
