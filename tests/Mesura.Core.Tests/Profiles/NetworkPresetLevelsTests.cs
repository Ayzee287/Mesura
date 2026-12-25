using Mesura.Core.Hardware;
using Mesura.Core.Profiles;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Profiles;

/// <summary>
/// The owner's final D-2 (2026-12-17): all five per-maker network presets are ticked defaults of Mesura Reference and Maximum performance; each reaches every
/// compatible adapter on the PC, skips a PC with no such adapter or another maker's adapter with the reason, never reports a value it couldn't write or read
/// back as done, can be unticked one by one, and is undone on every adapter it changed. The levels are the ones this build ships; the adapters are stand-ins
/// built from real driver keyword lists. Nothing here says the presets were validated on real hardware: that is a separate task.
/// </summary>
public sealed class NetworkPresetLevelsTests
{
    private static readonly WindowsCatalog Catalog = WindowsCatalog.Default;
    private static readonly OptimizationProfiles Profiles = OptimizationProfiles.Default;
    private static readonly string[] OffOn = ["Disabled", "Enabled"];

    private static readonly string[] Presets =
        ["network.preset-realtek-ethernet", "network.preset-intel-ethernet", "network.preset-killer-ethernet", "network.preset-intel-wifi", "network.preset-realtek-wifi"];

    private const string Realtek1 = "{A1000000-0000-0000-0000-000000000001}";
    private const string Realtek2 = "{A1000000-0000-0000-0000-000000000002}";
    private const string IntelEth = "{A2000000-0000-0000-0000-000000000001}";
    private const string KillerOnIntel = "{A3000000-0000-0000-0000-000000000001}";
    private const string IntelWifi = "{B1000000-0000-0000-0000-000000000001}";
    private const string Virtual = "{C1000000-0000-0000-0000-000000000001}";

    private static IEnumerable<OptimizationProfile> Levels => [Profiles.ById("recommended-gaming")!, Profiles.ById("maximum-performance")!];

    // ---- stand-ins -------------------------------------------------------------------------------------------------------------------------------------------

    private static AdapterPropertyReading Enum(string keyword, string current, string[] registry, string[] display) =>
        new(keyword, keyword, current, display[Array.IndexOf(registry, current)], registry, display);

    private static Dictionary<string, AdapterPropertyReading> Props(params AdapterPropertyReading[] items) => items.ToDictionary(p => p.Keyword, StringComparer.OrdinalIgnoreCase);

    private static AdapterReading Ethernet(string guid, string name, string description, string vendor, int pci, Dictionary<string, AdapterPropertyReading> props, bool physical = true) =>
        new(guid, name, description, vendor, pci, "1.0", "2025-01-01", AdapterKind.Ethernet, physical, true, props, new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), true);

    // Realtek 2.5GbE as rtcx21x64.inf declares it.
    private static AdapterReading Realtek(string guid, string name) => Ethernet(guid, name, "Realtek Gaming 2.5GbE Family Controller", "Realtek", 0x10EC, Props(
        Enum("EnableGreenEthernet", "1", ["0", "1"], OffOn), Enum("*EEE", "1", ["0", "1"], OffOn), Enum("*InterruptModeration", "1", ["0", "1"], OffOn),
        new("*ReceiveBuffers", "Receive Buffers", "256", "256", [], [], 32, 512, 1)));

    // Intel I225 keywords (nete1e3e.inf / net1ic64.inf).
    private static Dictionary<string, AdapterPropertyReading> I225Props() => Props(
        Enum("*InterruptModeration", "1", ["0", "1"], OffOn), Enum("*EEE", "1", ["0", "1"], OffOn), Enum("ReduceSpeedOnPowerDown", "1", ["0", "1"], OffOn),
        Enum("ULPMode", "1", ["0", "1"], OffOn), new("*ReceiveBuffers", "Receive Buffers", "256", "256", [], [], 80, 2048, 1));

    private static AdapterReading Intel() => Ethernet(IntelEth, "Ethernet 2", "Intel(R) Ethernet Controller (3) I225-V", "Intel", 0x8086, I225Props());

    // A Killer E3100 is Intel I225 silicon on Intel's driver: the maker field says Intel, the name says Killer.
    private static AdapterReading KillerE3100() => Ethernet(KillerOnIntel, "Ethernet 3", "Killer E3100G 2.5 Gigabit Ethernet Controller", "Intel", 0x8086, I225Props());

    private static AdapterReading Wifi() => new(IntelWifi, "Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", "Intel", 0x8086, "24.70.0.3", "2026-07-29", AdapterKind.WiFi, true, true, Props(
            Enum("MIMOPowerSaveMode", "0", ["0", "1", "2", "3"], ["Auto SMPS", "Static SMPS", "Dynamic SMPS", "No SMPS"]),
            Enum("RoamAggressiveness", "2", ["0", "1", "2", "3", "4"], ["1. Lowest", "2. Medium-Low", "3. Medium", "4. Medium-High", "5. Highest"]),
            Enum("RoamingPreferredBandType", "0", ["0", "1", "2"], ["1. No Preference", "2. Prefer 2.4GHz band", "3. Prefer 5GHz band"])),
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase), null);

    // A Hyper-V switch adapter that carries a maker's name: never hardware, never written.
    private static AdapterReading VirtualSwitch() => Realtek(Virtual, "vEthernet (Default Switch)") with { Physical = false, Description = "Hyper-V Virtual Ethernet Adapter (Realtek)" };

    private static FakeWindows Pc(params AdapterReading[] adapters) => new() { Adapters = [.. adapters], PolicyEdition = true, PhysicalMemoryBytes = 32UL << 30 };

    private static HardwareProfile Hardware(FakeWindows pc) => new(
        new WindowsPlatform(26100, "Professional", "24H2", true), DeviceForm.Desktop, new PowerPlatform(false, false, true),
        new CpuProfile("Test CPU", CpuMaker.Amd, 8, 16, false), 32UL << 30,
        [new GpuProfile("Test GPU", GpuMaker.Nvidia, 0x10DE, 1, "1.0", false)], [],
        [.. (pc.Adapters ?? []).Where(a => a.Physical).Select(a => new NetworkProfile(a.Name, a.Kind, a.Vendor, a.Up))]);

    private static ProfilePlan Plan(OptimizationProfile level, FakeWindows pc, ProfileChoices? choices = null) =>
        ProfilePlanner.Plan(level, Catalog, Hardware(pc), pc, id => Catalog.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null, choices: choices);

    private static string Value(FakeWindows pc, string guid, string keyword) => pc.Adapters!.Single(a => a.InterfaceGuid == guid).Properties[keyword].RegistryValue;

    private static IReadOnlyList<string> PresetsIn(ProfilePlan plan) => [.. plan.OperationIds.Where(id => id.StartsWith("network.preset-", StringComparison.Ordinal))];

    private static FakeWindows Desktop() => Pc(Realtek(Realtek1, "Ethernet"), Realtek(Realtek2, "Ethernet 4"), Intel(), Wifi(), VirtualSwitch());

    // ---- the composition -------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void All_five_presets_are_ticked_defaults_of_both_levels_and_each_can_be_unticked_on_its_own()
    {
        var pc = Desktop();
        foreach (var level in Levels)
        {
            Assert.All(Presets, id => Assert.Equal(EntryRole.Default, level.Entries.Single(e => e.OperationId == id).Role));
            Assert.All(Presets, id => Assert.Contains(id, Catalog.PresetById(level.Id)!.OperationIds));

            foreach (var id in new[] { "network.preset-realtek-ethernet", "network.preset-intel-ethernet", "network.preset-intel-wifi" })
            {
                var plan = Plan(level, pc, new ProfileChoices(new HashSet<string>(), new Dictionary<string, bool> { [id] = false }));

                Assert.False(plan.Entry(id)!.Included);
                Assert.Equal(EntryState.ToApply, plan.Entry(id)!.State);   // still offered: one tick brings it back
                Assert.DoesNotContain(id, plan.OperationIds);
                Assert.Equal(2, PresetsIn(plan).Count);                    // the other two matching presets stay ticked
            }
        }
    }

    // ---- several adapters ------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_pc_with_several_adapters_gets_every_matching_preset_ticked_and_the_others_say_why_not()
    {
        var pc = Desktop();
        foreach (var level in Levels)
        {
            var plan = Plan(level, pc);

            Assert.Equal(["network.preset-realtek-ethernet", "network.preset-intel-ethernet", "network.preset-intel-wifi"], PresetsIn(plan));
            Assert.All(PresetsIn(plan), id => Assert.True(plan.Entry(id)!.Included, id));

            // Another maker's Ethernet and Wi-Fi are here, so these two are "not for these adapters", with both makers named; nothing is wrong with the PC.
            var killer = plan.Entry("network.preset-killer-ethernet")!;
            Assert.Equal(EntryState.Unsupported, killer.State);
            Assert.Equal(PlanReason.AdapterMakerPrefix + "ethernet", killer.Reason);
            Assert.Contains("Killer", killer.Detail, StringComparison.Ordinal);
            var realtekWifi = plan.Entry("network.preset-realtek-wifi")!;
            Assert.Equal(EntryState.Unsupported, realtekWifi.State);
            Assert.Equal(PlanReason.AdapterMakerPrefix + "wifi", realtekWifi.Reason);
        }
    }

    [Fact]
    public void Applying_the_planned_presets_sets_every_compatible_adapter_reads_each_back_and_undo_puts_every_one_back()
    {
        var pc = Desktop();
        var plan = Plan(Profiles.ById("recommended-gaming")!, pc);
        var configurator = new WindowsConfigurator(pc, pc, Catalog);

        var applied = configurator.Apply([.. PresetsIn(plan).Select(id => Catalog.ById(id)!)], TestContext.Current.CancellationToken);

        Assert.All(applied, o => Assert.Equal(WindowsOpStatus.Applied, o.Status));
        foreach (var guid in new[] { Realtek1, Realtek2 })
        {
            Assert.Equal("0", Value(pc, guid, "*InterruptModeration"));
            Assert.Equal("0", Value(pc, guid, "*EEE"));
            Assert.Equal("0", Value(pc, guid, "EnableGreenEthernet"));
            Assert.Equal("512", Value(pc, guid, "*ReceiveBuffers"));
        }

        Assert.Equal("0", Value(pc, IntelEth, "*InterruptModeration"));
        Assert.Equal("0", Value(pc, IntelEth, "ReduceSpeedOnPowerDown"));
        Assert.Equal("2048", Value(pc, IntelEth, "*ReceiveBuffers"));
        Assert.Equal("3", Value(pc, IntelWifi, "MIMOPowerSaveMode"));
        Assert.DoesNotContain(pc.Writes, w => w.Contains(Virtual, StringComparison.Ordinal));   // the virtual switch named "Realtek" is never written

        // Every change is recorded against its own adapter, so Undo addresses each card by its interface GUID.
        var realtek = applied.Single(o => o.OperationId == "network.preset-realtek-ethernet");
        Assert.Contains(realtek.Changes, c => c.Path == Realtek1);
        Assert.Contains(realtek.Changes, c => c.Path == Realtek2);

        var reverted = configurator.Revert(applied);

        Assert.All(reverted, o => Assert.Equal(WindowsOpStatus.Reverted, o.Status));
        foreach (var guid in new[] { Realtek1, Realtek2 })
        {
            Assert.Equal("1", Value(pc, guid, "*InterruptModeration"));
            Assert.Equal("256", Value(pc, guid, "*ReceiveBuffers"));
        }

        Assert.Equal("1", Value(pc, IntelEth, "ReduceSpeedOnPowerDown"));
        Assert.Equal("256", Value(pc, IntelEth, "*ReceiveBuffers"));
        Assert.Equal("0", Value(pc, IntelWifi, "MIMOPowerSaveMode"));
    }

    [Fact]
    public void A_preset_its_driver_refuses_fails_alone_with_its_cause_and_is_never_reported_as_applied()
    {
        var pc = Desktop();
        pc.FailAdapterKey = "ReduceSpeedOnPowerDown";   // only Intel's driver declares it: Intel Ethernet refuses part-way
        pc.FailAdapterWith = new WindowsWriteException("Windows refused the change (exit code 1): the driver doesn't accept this value.", WindowsFailure.ValueRefused);
        var plan = Plan(Profiles.ById("maximum-performance")!, pc);

        var outcomes = new WindowsConfigurator(pc, pc, Catalog).Apply([.. PresetsIn(plan).Select(id => Catalog.ById(id)!)], TestContext.Current.CancellationToken);

        var intel = outcomes.Single(o => o.OperationId == "network.preset-intel-ethernet");
        Assert.Equal(WindowsOpStatus.Failed, intel.Status);
        Assert.False(intel.Ok);
        Assert.Equal(WindowsFailure.ValueRefused, intel.Failure);
        Assert.Contains("I225-V", intel.Detail, StringComparison.Ordinal);                 // the adapter
        Assert.Contains("ReduceSpeedOnPowerDown", intel.Detail, StringComparison.Ordinal); // the setting
        Assert.Empty(intel.Changes);                                                        // nothing is left recorded as changed
        Assert.Equal("1", Value(pc, IntelEth, "*InterruptModeration"));                    // what it had written first was put back
        Assert.Equal("256", Value(pc, IntelEth, "*ReceiveBuffers"));

        // The other adapters' presets are their own operations: they are applied and say so.
        Assert.Equal(WindowsOpStatus.Applied, outcomes.Single(o => o.OperationId == "network.preset-realtek-ethernet").Status);
        Assert.Equal(WindowsOpStatus.Applied, outcomes.Single(o => o.OperationId == "network.preset-intel-wifi").Status);
    }

    [Fact]
    public void A_refusal_on_one_of_two_cards_of_one_maker_puts_both_back_and_fails_the_preset()
    {
        // All-or-nothing per preset (D023): the first Realtek card's driver doesn't declare Green Ethernet, the second one's does and refuses it, so the first
        // card's values are put back too and nothing reads as applied.
        var first = Realtek(Realtek1, "Ethernet");
        first = first with { Properties = first.Properties.Where(p => p.Key != "EnableGreenEthernet").ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase) };
        var pc = Pc(first, Realtek(Realtek2, "Ethernet 4"));
        pc.FailAdapterKey = "EnableGreenEthernet";

        var outcome = new WindowsConfigurator(pc, pc, Catalog).Apply([Catalog.ById("network.preset-realtek-ethernet")!], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Empty(outcome.Changes);
        Assert.Contains("Ethernet 4", outcome.Detail, StringComparison.Ordinal);
        Assert.Contains(pc.Writes, w => w.Contains(Realtek1, StringComparison.Ordinal));   // the first card had been written…
        Assert.Equal("1", Value(pc, Realtek1, "*InterruptModeration"));                    // …and is back as it was
        Assert.Equal("1", Value(pc, Realtek1, "*EEE"));
        Assert.Equal("256", Value(pc, Realtek1, "*ReceiveBuffers"));
        Assert.Equal("1", Value(pc, Realtek2, "*InterruptModeration"));
        Assert.Equal("1", Value(pc, Realtek2, "*EEE"));
    }

    // ---- no adapter, an incompatible driver ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_missing_kind_of_adapter_is_skipped_with_the_reason_and_a_pc_with_no_adapter_at_all_applies_none()
    {
        foreach (var level in Levels)
        {
            // A laptop with Wi-Fi only: the three Ethernet presets are not for it ("no Ethernet adapter"), the Wi-Fi preset is planned.
            var laptop = Plan(level, Pc(Wifi()));
            Assert.Equal(["network.preset-intel-wifi"], PresetsIn(laptop));
            foreach (var id in new[] { "network.preset-realtek-ethernet", "network.preset-intel-ethernet", "network.preset-killer-ethernet" })
            {
                Assert.Equal(EntryState.Unsupported, laptop.Entry(id)!.State);
                Assert.Equal("hardware.network.ethernet", laptop.Entry(id)!.Reason);
            }

            // No physical adapter at all (only a virtual switch): the hardware profile can't tell "none" from "not read", so every preset is "can't tell"
            // and none is applied (an existing rule of the planner, unchanged).
            var none = Plan(level, Pc(VirtualSwitch()));
            Assert.Empty(PresetsIn(none));
            Assert.All(Presets, id => Assert.Equal(EntryState.CantTell, none.Entry(id)!.State));
        }
    }

    [Fact]
    public void A_compatible_maker_whose_driver_offers_none_of_the_settings_is_skipped_with_the_reason_and_the_rest_still_applies()
    {
        var bare = Ethernet(Realtek1, "Ethernet", "Realtek PCIe GbE Family Controller", "Realtek", 0x10EC,
            Props(Enum("*SpeedDuplex", "0", ["0", "6"], ["Auto Negotiation", "1.0 Gbps Full Duplex"])));
        var pc = Pc(bare with { AllowTurnOff = null }, Wifi());
        var plan = Plan(Profiles.ById("recommended-gaming")!, pc);

        var realtek = plan.Entry("network.preset-realtek-ethernet")!;
        Assert.Equal(EntryState.Unsupported, realtek.State);
        Assert.Equal(PlanReason.AdapterDriver, realtek.Reason);
        Assert.Contains("offers none of these settings", realtek.Detail, StringComparison.Ordinal);
        Assert.Equal(["network.preset-intel-wifi"], PresetsIn(plan));
    }

    // ---- one card that two presets are for -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_killer_card_on_intel_silicon_is_reached_by_both_presets_without_a_conflict_and_is_undone_to_its_own_values()
    {
        // The Killer preset finds it by its name, the Intel preset by its maker field; both ask for the same values of the keywords they share, so the second
        // one finds them already set. Undo restores the driver's own previous values.
        var pc = Pc(KillerE3100());
        var plan = Plan(Profiles.ById("maximum-performance")!, pc);
        Assert.Equal(["network.preset-intel-ethernet", "network.preset-killer-ethernet"], PresetsIn(plan));
        Assert.Empty(LevelPlanning.ConditionAwareConflicts(Profiles.ById("maximum-performance")!, Catalog));

        var configurator = new WindowsConfigurator(pc, pc, Catalog);
        var applied = configurator.Apply([.. PresetsIn(plan).Select(id => Catalog.ById(id)!)], TestContext.Current.CancellationToken);

        Assert.All(applied, o => Assert.True(o.Ok, $"{o.OperationId}: {o.Status} {o.Detail}"));
        Assert.Equal("0", Value(pc, KillerOnIntel, "*InterruptModeration"));
        Assert.Equal("2048", Value(pc, KillerOnIntel, "*ReceiveBuffers"));
        Assert.Equal(pc.Writes.Count, pc.Writes.Distinct(StringComparer.Ordinal).Count());   // nothing written twice

        configurator.Revert(applied);

        Assert.Equal("1", Value(pc, KillerOnIntel, "*InterruptModeration"));
        Assert.Equal("1", Value(pc, KillerOnIntel, "*EEE"));
        Assert.Equal("256", Value(pc, KillerOnIntel, "*ReceiveBuffers"));
    }

    // ---- after the apply: devices that change, drivers that change, a second apply and a second undo (product quality, Phase 2) ---------------------------------

    private static (FakeWindows Pc, WindowsConfigurator Engine, IReadOnlyList<WindowsOpOutcome> Applied) AppliedRealtek()
    {
        var pc = Desktop();
        var engine = new WindowsConfigurator(pc, pc, Catalog);
        var applied = engine.Apply([Catalog.ById("network.preset-realtek-ethernet")!], TestContext.Current.CancellationToken);
        Assert.Equal(WindowsOpStatus.Applied, Assert.Single(applied).Status);
        return (pc, engine, applied);
    }

    [Fact]
    public void Undo_after_a_card_was_reinstalled_under_a_new_identity_restores_the_card_still_here_and_writes_nothing_to_the_other()
    {
        var (pc, engine, applied) = AppliedRealtek();
        const string Reinstalled = "{A1000000-0000-0000-0000-0000000000FF}";
        var at = pc.Adapters!.FindIndex(a => a.InterfaceGuid == Realtek2);
        pc.Adapters[at] = Realtek(Reinstalled, "Ethernet 4");   // the driver was reinstalled: same card, new interface GUID, the driver's defaults
        pc.Writes.Clear();

        var undo = Assert.Single(engine.Revert(applied));

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);   // the first card was put back and read back
        Assert.Equal("1", Value(pc, Realtek1, "*InterruptModeration"));
        Assert.Equal("256", Value(pc, Realtek1, "*ReceiveBuffers"));
        Assert.All(pc.Writes, w => Assert.Contains(Realtek1, w, StringComparison.Ordinal));   // nothing written to an identity the run never saw
        Assert.NotNull(undo.Left);
        Assert.Equal(applied.Single().Changes.Count(c => c.Path == Realtek2), undo.Left!.Count);   // every change the run made on the card that left
        Assert.All(undo.Left, l => Assert.Equal(LeftReason.Gone, l.Why));                  // said as "not on this PC now", never "changed since"
        Assert.Contains("not on this PC now", undo.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("changed since", undo.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Undo_when_the_adapters_cannot_be_read_writes_nothing_and_says_it_could_not_read_them()
    {
        var (pc, engine, applied) = AppliedRealtek();
        var kept = pc.Adapters;
        pc.Adapters = null;   // the adapter query fails now
        pc.Writes.Clear();

        var undo = Assert.Single(engine.Revert(applied));

        Assert.Equal(WindowsOpStatus.RevertSkipped, undo.Status);
        Assert.Empty(pc.Writes);
        Assert.All(undo.Left!, l => Assert.Equal(LeftReason.Unreadable, l.Why));
        Assert.Contains("couldn't be read now", undo.Detail, StringComparison.Ordinal);

        pc.Adapters = kept;   // readable again: the run's own record still offers the undo, and it now goes through
        Assert.Equal(WindowsOpStatus.Reverted, Assert.Single(engine.Revert(applied)).Status);
        Assert.Equal("1", Value(pc, Realtek2, "*EEE"));
    }

    [Fact]
    public void Undo_whose_old_value_an_updated_driver_refuses_fails_with_the_cause_and_stays_offered_for_that_setting()
    {
        // S-08: a driver update dropped the old receive-buffer value from its valid list; putting it back is refused.
        var (pc, engine, applied) = AppliedRealtek();
        pc.FailAdapterKey = "*ReceiveBuffers";
        pc.FailAdapterWith = new WindowsWriteException("Windows refused the change: the value isn't valid for this driver.", WindowsFailure.ValueRefused);

        var undo = Assert.Single(engine.Revert(applied));

        Assert.Equal(WindowsOpStatus.Failed, undo.Status);
        Assert.False(undo.Ok);
        Assert.Equal(WindowsFailure.ValueRefused, undo.Failure);
        Assert.Contains("*ReceiveBuffers", undo.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(undo.Changes, c => c.Name == "*ReceiveBuffers");   // not recorded as put back
        Assert.Equal("512", Value(pc, Realtek1, "*ReceiveBuffers"));             // still what the run wrote, so the run's Undo still covers it
        Assert.Equal("1", Value(pc, Realtek1, "*EEE"));                           // the settings the driver accepted were put back

        pc.FailAdapterKey = null;   // the driver accepts it again (or an older driver is back): a second Undo of the same run finishes the job
        var second = Assert.Single(engine.Revert(applied));
        Assert.Equal(WindowsOpStatus.Reverted, second.Status);
        Assert.Equal("256", Value(pc, Realtek1, "*ReceiveBuffers"));
        Assert.Contains(second.Left!, l => l.Why == LeftReason.AlreadyBack);
    }

    [Fact]
    public void A_card_removed_between_the_plan_and_the_apply_is_not_written_and_its_preset_is_not_reported_as_applied()
    {
        var pc = Pc(Realtek(Realtek1, "Ethernet"), Wifi());
        var plan = Plan(Profiles.ById("recommended-gaming")!, pc);
        Assert.Contains("network.preset-realtek-ethernet", PresetsIn(plan));
        pc.Adapters!.RemoveAll(a => a.InterfaceGuid == Realtek1);   // unplugged (USB) or disabled before Apply

        var outcome = Assert.Single(new WindowsConfigurator(pc, pc, Catalog).Apply([Catalog.ById("network.preset-realtek-ethernet")!], TestContext.Current.CancellationToken));

        Assert.NotEqual(WindowsOpStatus.Applied, outcome.Status);
        Assert.Empty(outcome.Changes);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void Applying_twice_changes_nothing_the_second_time_and_a_second_undo_finds_everything_already_back()
    {
        var (pc, engine, applied) = AppliedRealtek();
        pc.Writes.Clear();

        var again = Assert.Single(engine.Apply([Catalog.ById("network.preset-realtek-ethernet")!], TestContext.Current.CancellationToken));
        Assert.Equal(WindowsOpStatus.AlreadyApplied, again.Status);
        Assert.Empty(again.Changes);
        Assert.Empty(pc.Writes);

        Assert.Equal(WindowsOpStatus.Reverted, Assert.Single(engine.Revert(applied)).Status);
        pc.Writes.Clear();
        var second = Assert.Single(engine.Revert(applied));

        Assert.Equal(WindowsOpStatus.RevertSkipped, second.Status);
        Assert.Empty(pc.Writes);
        Assert.All(second.Left!, l => Assert.Equal(LeftReason.AlreadyBack, l.Why));
        Assert.Contains("already as before the run", second.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Undo_leaves_a_setting_changed_since_by_hand_and_says_so()
    {
        var (pc, engine, applied) = AppliedRealtek();
        var at = pc.Adapters!.FindIndex(a => a.InterfaceGuid == Realtek1);
        var props = new Dictionary<string, AdapterPropertyReading>(pc.Adapters[at].Properties, StringComparer.OrdinalIgnoreCase);
        props["*ReceiveBuffers"] = props["*ReceiveBuffers"] with { RegistryValue = "1024" };   // set by hand in Device Manager since
        pc.Adapters[at] = pc.Adapters[at] with { Properties = props };

        var undo = Assert.Single(engine.Revert(applied));

        Assert.Equal("1024", Value(pc, Realtek1, "*ReceiveBuffers"));
        var left = Assert.Single(undo.Left!);
        Assert.Equal(LeftReason.Changed, left.Why);
        Assert.Contains("*ReceiveBuffers", left.Target, StringComparison.Ordinal);
    }

    [Fact]
    public void An_undo_record_keeps_why_each_setting_was_left_and_an_older_record_without_it_still_reads()
    {
        var (pc, engine, applied) = AppliedRealtek();
        pc.Adapters!.RemoveAll(a => a.InterfaceGuid == Realtek2);
        var undo = engine.Revert(applied);
        var run = Mesura.Core.Setup.SetupRun.Create("20261217T120000Z-windows-revert", "windows-revert", null, "2026-12-17T12:00:00Z", "2026-12-17T12:00:01Z", [], [], undo);

        var read = Mesura.Core.Setup.SetupRun.FromJson(run.ToJson());

        Assert.Equal(undo.Single().Left!.Select(l => (l.Target, l.Why)), read.WindowsSteps.Single().Left!.Select(l => (l.Target, l.Why)));
        var old = run with { Windows = [.. run.WindowsSteps.Select(w => w with { Left = null })] };
        Assert.DoesNotContain("\"left\"", old.ToJson(), StringComparison.Ordinal);
        Assert.Null(Mesura.Core.Setup.SetupRun.FromJson(old.ToJson()).WindowsSteps.Single().Left);
    }
}
