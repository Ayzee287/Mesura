using Mesura.Core.Support;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0.0 Stable, the OD-5 audit before publication (2026-12-14): a writer not validated on real hardware is held back by what it writes, not only by its operation's id. Before this, the ten
/// held-back operations were left out of the catalog by id, so an edited catalog copy (used by a Mesura that runs without administrator rights) could declare the same Windows token or GPU
/// write under another id and reach the writer. Now the catalog refuses such an entry and the engine refuses the write before anything is read for it or journaled, whatever named it; undo of a
/// change made earlier still works, and hardware-accelerated GPU scheduling (an ordinary registry value released in 0.x, owner decision G3) is not touched. In a Release build the
/// <c>MESURA_EXPERIMENTAL</c> variable is not read at all (<see cref="StableSwitchLockTests"/>), so these hold there whatever it says.
/// </summary>
public sealed class HeldBackWriterBoundaryTests
{
    /// <summary>A developer's Debug run with switches set in the environment would lift the hold-back on purpose; these tests describe the product, where none is on.</summary>
    private static bool SwitchesOff() => Experimental.Active().Count == 0;

    public static TheoryData<string, string> Writers() => new()
    {
        { "display.windowed-optimizations-on", Experimental.WindowsGraphicsTokens },
        { "display.windows-vrr-on", Experimental.WindowsGraphicsTokens },
        { "gpu.nvidia-power-max", Experimental.GraphicsNvidia },
        { "gpu.nvidia-low-latency-on", Experimental.GraphicsNvidia },
        { "gpu.nvidia-shader-cache-unlimited", Experimental.GraphicsNvidia },
        { "gpu.nvidia-vrr-set", Experimental.GraphicsNvidia },
        { "gpu.amd-anti-lag-on", Experimental.GraphicsAmd },
        { "gpu.amd-frtc-vrr-cap", Experimental.GraphicsAmd },
        { "gpu.amd-sam-on", Experimental.GraphicsAmd },
        { "gpu.amd-freesync-on", Experimental.GraphicsAmd },
    };

    [Fact]
    public void Every_held_back_operation_is_held_back_by_its_writer_too_and_the_catalog_the_product_reads_holds_no_such_writer()
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");
        Assert.Equal(10, Writers().Count);
        Assert.Equal(WindowsCatalog.WithheldIds.Order(StringComparer.Ordinal), Writers().Select(r => r.Data.Item1).Order(StringComparer.Ordinal));
        Assert.All(WindowsCatalog.WithheldIds, id => Assert.NotNull(WindowsCatalog.HeldBackWriter(WindowsCatalog.Full.ById(id)!)));
        Assert.All(WindowsCatalog.Default.Operations, op => Assert.Null(WindowsCatalog.HeldBackWriter(op)));

        // The two primitives exist only in held-back operations: nothing released writes a Windows token or a GPU driver setting.
        Assert.All(WindowsCatalog.Full.Operations.Where(o => o.RegistryTokens.Count > 0 || o.GpuSettings.Count > 0), op => Assert.True(WindowsCatalog.IsWithheld(op.Id), op.Id));
    }

    [Theory]
    [MemberData(nameof(Writers))]
    public void An_edited_catalog_cannot_reach_a_held_back_writer_under_another_id(string id, string feature)
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");
        var json = WindowsCatalog.BuiltInJson();
        var declaration = $"\"id\": \"{id}\"";
        Assert.Contains(declaration, json, StringComparison.Ordinal);

        var renamed = json.Replace(declaration, $"\"id\": \"my.copy-of-{id}\"", StringComparison.Ordinal);

        var error = Assert.Throws<FormatException>(() => WindowsCatalog.Parse(renamed));
        Assert.Contains($"my.copy-of-{id}", error.Message, StringComparison.Ordinal);
        Assert.Contains("holds back until it is validated on real hardware", error.Message, StringComparison.Ordinal);
        Assert.Contains(feature, error.Message, StringComparison.Ordinal);

        // The built-in catalog as shipped (and an unedited copy of it) still loads: the held-back entries are left out by id.
        Assert.Null(WindowsCatalog.Parse(json).ById(id));
    }

    [Theory]
    [MemberData(nameof(Writers))]
    public void The_engine_refuses_a_held_back_writer_whatever_named_it_and_reads_journals_and_writes_nothing(string id, string feature)
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");
        _ = feature;
        var pc = new FakeWindows
        {
            Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, false, 0, null, GpuTarget.Gaming),
            DisplaySync = SyncFixtures.Met(Mesura.Core.GpuControl.GpuRoles.NvidiaVendorId),
        };
        var journal = new MemoryJournal();

        // The product's engine (no test hook): the operation comes straight from the full catalog, as a caller that bypassed the product's catalog would hand it over.
        var outcome = new WindowsConfigurator(pc, pc, WindowsCatalog.Default).Apply([WindowsCatalog.Full.ById(id)!], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal(WindowsConfigurator.HeldBackDetail, outcome.Detail);
        Assert.Empty(outcome.Changes);
        Assert.Equal(0, journal.Count);
        Assert.Empty(pc.Writes);
        Assert.Empty(pc.GpuChangeIds);
    }

    [Fact]
    public void A_change_made_while_a_switch_was_on_is_still_undone_by_the_products_engine()
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");
        const string value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(Mesura.Core.GpuControl.GpuRoles.NvidiaVendorId) };
        pc.Registry[value] = (RegistryKind.String, "AutoHDREnable=1;VRROptimizeEnable=0;");

        // As an earlier build or the validation build made it.
        var applied = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("display.windows-vrr-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, applied.Status);

        var undo = new WindowsConfigurator(pc, pc, WindowsCatalog.Default).Revert([applied], new MemoryJournal()).Single();

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.Equal("AutoHDREnable=1;VRROptimizeEnable=0;", pc.Registry[value].Value);
    }

    [Fact]
    public void Hardware_accelerated_gpu_scheduling_is_an_ordinary_released_registry_operation_and_is_not_held_back()
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");
        var hags = WindowsCatalog.Default.ById("gpu.hardware-scheduling-on");

        Assert.NotNull(hags);
        Assert.False(WindowsCatalog.IsWithheld(hags!.Id));
        Assert.Null(WindowsCatalog.HeldBackWriter(hags));
        Assert.Empty(hags.RegistryTokens);
        Assert.Empty(hags.GpuSettings);
        var registry = Assert.Single(hags.Registry);
        Assert.Equal(("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", "2"), (registry.Hive, registry.Path, registry.Name, registry.Value));
    }
}
