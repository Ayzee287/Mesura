using Mesura.Core.GpuControl;
using Mesura.Core.Raw;
using Mesura.Platform.Windows.Collectors;
using Mesura.Platform.Windows.Gpu;

namespace Mesura.Platform.Tests.Gpu;

/// <summary>
/// The role reader's inputs (1.0 P1): what DXCore gives becomes the rule's facts without a value being invented, and Windows' high-performance order covers exactly the adapters Windows lists. The
/// second test reads this PC through DXCore (read only): on the development PC that is one Intel iGPU and the Basic Render Driver, so it proves the calls, not the rule on a hybrid (HW-R1).
/// </summary>
public sealed class GpuRoleReaderTests
{
    [Fact]
    public void A_dxcore_adapter_becomes_the_rules_fact_and_a_flag_dxcore_did_not_give_stays_unknown()
    {
        var adapter = new GraphicsAdapter("0000000000009F60", Reading.Known("Intel(R) Iris(R) Xe Graphics"),
            Reading.Missing<PciIds>(MissingReason.NotSupported, "HardwareIDParts not supported"), Reading.Known(new PciHardwareId(0x8086, 0x9A49, 0x30CE103C, 1)),
            Reading.Missing<bool>(MissingReason.NotSupported, "IsIntegrated not supported"), Reading.Known(true), Reading.Known("32.0.101.7088"), Reading.Known(128UL << 20));

        var fact = GpuRoleReader.Fact(adapter);

        Assert.Equal("0000000000009F60", fact.Luid);
        Assert.Equal((0x8086, 0x9A49, 1), (fact.VendorId!.Value, fact.DeviceId!.Value, fact.RevisionId!.Value));   // the combined hardware id when the parts aren't offered
        Assert.Null(fact.Integrated);   // not read: never taken for "discrete"
        Assert.True(fact.Hardware);
        Assert.Equal(128UL << 20, fact.DedicatedMemoryBytes);
    }

    [Fact]
    public void Host_read_windows_high_performance_order_ranks_exactly_the_adapters_windows_lists()
    {
        var listed = AdapterCollector.Collect().Adapters.Select(a => a.AdapterId).Order(StringComparer.Ordinal).ToList();

        var order = AdapterCollector.HighPerformanceOrder(out var problem);

        if (order is null)
        {
            // A Windows whose DXCore doesn't offer the order: said, never replaced by the enumeration order.
            Assert.False(string.IsNullOrEmpty(problem));
            return;
        }

        Assert.Null(problem);
        Assert.Equal(listed, order.Order(StringComparer.Ordinal));

        var roles = GpuRoleReader.Read();
        Assert.Equal(listed.Count, roles.Adapters.Count);
        Assert.NotEqual(GpuRoleBasis.AdaptersUnreadable, roles.Basis);
    }
}
