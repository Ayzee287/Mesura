using Mesura.Core.GpuControl;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.GpuRoleRule;

/// <summary>
/// 1.0 F9-01 (Feature Complete audit, criteria 8 and 10 of the audit's section 12): one place that walks every way a held-back graphics writer could reach the PC with its switch off and checks
/// that none does (the catalog the product loads, every preset, the Graphics page's offer, the command line's switch table, per-game NVIDIA), and that no software path claims a validation the table
/// does not hold. Each surface has its own tests too; this one fails if a new held-back writer is added to one surface and forgotten on another. Tests run with every switch off.
/// </summary>
public sealed class F9FeatureCompleteGuardTests
{
    public static TheoryData<string> Withheld() => [.. WindowsCatalog.WithheldIds];

    [Theory]
    [MemberData(nameof(Withheld))]
    public void A_held_back_operation_reaches_no_surface_with_its_switch_off(string id)
    {
        Assert.True(WindowsCatalog.IsHeldBack(id));
        Assert.Null(WindowsCatalog.Default.ById(id));                                                         // not in the catalog the product loads, so not in All settings or a level
        Assert.DoesNotContain(WindowsCatalog.Default.Presets, p => p.OperationIds.Contains(id, StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(GraphicsFunctions.Offered(WindowsCatalog.Full, WindowsCatalog.IsHeldBack), o => o.Id == id);   // not on the Graphics page, even from the full catalog
        Assert.NotNull(WindowsCatalog.WithheldById(id));                                                      // its records still undo
        Assert.False(GraphicsValidation.For(id)!.ValidatedInThisVersion);                                     // held back = not validated on hardware in this version (OD-5, D1)
        Assert.False(GraphicsValidation.Releasable(id));
    }

    [Theory]
    [InlineData("nvidia", "power-mode")]
    [InlineData("nvidia", "low-latency")]
    [InlineData("nvidia", "frame-limit")]
    [InlineData("nvidia", "shader-cache-size")]
    [InlineData("nvidia", "vsync")]
    [InlineData("amd", "frtc")]
    [InlineData("amd", "antilag")]    // F5-02 (owner decision D1)
    [InlineData("amd", "sam")]
    [InlineData("amd", "freesync")]
    public void Every_command_line_write_of_a_held_back_writer_is_held_back_too(string vendor, string feature)
    {
        Assert.NotNull(GraphicsValidation.CommandLineSwitch(vendor, feature));
        Assert.True(GraphicsValidation.CommandLineWriteHeldBack(vendor, feature));
    }

    [Fact]
    public void Per_game_nvidia_is_held_back_and_model_verified_only()
    {
        Assert.Equal(ValidationStatus.ModelVerified, GraphicsValidation.NvidiaPerGame.Status);
        Assert.True(GraphicsValidation.CommandLineWriteHeldBack("nvidia", "power-mode"));   // game-set uses the same switch as set
    }

    [Fact]
    public void Only_the_original_anti_lag_is_hardware_validated_and_it_is_marked_for_revalidation()
    {
        var validated = GraphicsValidation.Entries.Concat(GraphicsValidation.CommandLineEntries).Append(GraphicsValidation.NvidiaPerGame)
            .Where(e => e.Status == ValidationStatus.HardwareValidated).ToList();

        var antiLag = Assert.Single(validated);
        Assert.Equal("gpu.amd-anti-lag-on", antiLag.OperationId);
        Assert.True(antiLag.RevalidationPending);
    }

    [Fact]
    public void Every_graphics_writer_in_the_shipped_catalog_is_either_hardware_validated_or_not_a_driver_writer()
    {
        // What ships with every switch off: the Windows setting (HAGS), the guided entry, Game Bar's two settings, and the one validated driver writer.
        var shipped = WindowsCatalog.Default.Operations.Where(o => string.Equals(o.Category, GraphicsFunctions.Category, StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.All(shipped, o => Assert.True(GraphicsValidation.Releasable(o.Id), o.Id));
    }
}
