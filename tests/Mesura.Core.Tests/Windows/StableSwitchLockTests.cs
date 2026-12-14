using Mesura.Core.GpuControl;
using Mesura.Core.Support;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0.0 Stable (owner, 2026-12-14; OD-5, D1, D5): a held-back writer can't be switched on in the build the installer ships. <c>MESURA_EXPERIMENTAL</c> is read only by a Debug build or a
/// validation build made on purpose (<c>-p:MesuraValidationBuild=true</c>); in a Release build the variable set to <c>all</c> lifts nothing: not the catalog, not the presets, not the command
/// line's writes, not the driver step. Run in Release (the configuration the installer ships) this proves it; run in Debug it pins that developers keep the switch.
/// </summary>
public sealed class StableSwitchLockTests
{
    [Fact]
    public void A_release_build_ignores_the_variable_so_no_user_can_lift_a_hold_back()
    {
#if MESURA_EXPERIMENTAL_SWITCHES
        Assert.True(Experimental.SwitchesReadable);   // a Debug or validation build: the hardware procedures need the switch
#else
        Assert.False(Experimental.SwitchesReadable);
        var before = Environment.GetEnvironmentVariable(Experimental.Variable);
        try
        {
            Environment.SetEnvironmentVariable(Experimental.Variable, "all");

            Assert.Empty(Experimental.Active());
            Assert.Null(Experimental.Notice());
            Assert.All(Experimental.Known, k => Assert.False(Experimental.Enabled(k)));

            // Every held-back graphics operation stays held back and out of the product's catalog, so no preset, saved setup or `windows apply --id` can reach it.
            Assert.Equal(10, WindowsCatalog.WithheldIds.Count);
            Assert.All(WindowsCatalog.WithheldIds, id =>
            {
                Assert.True(WindowsCatalog.IsHeldBack(id), id);
                Assert.Null(WindowsCatalog.Default.ById(id));
            });

            // The command line's writes (NVIDIA Base Profile, every AMD write; D1) stay held back too.
            foreach (var (vendor, feature) in new[] { ("nvidia", "power-mode"), ("nvidia", "low-latency"), ("amd", "antilag"), ("amd", "sam"), ("amd", "freesync"), ("amd", "frtc") })
            {
                Assert.True(GraphicsValidation.CommandLineWriteHeldBack(vendor, feature), $"{vendor} {feature}");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(Experimental.Variable, before);
        }
#endif
    }

    [Fact]
    public void The_list_parser_still_answers_for_a_given_value_so_the_validation_build_keeps_working()
    {
        // The gate is only on reading the environment; the parser (used by the validation build and these tests) is unchanged.
        Assert.True(Experimental.Enabled(Experimental.GraphicsNvidia, "graphics-nvidia"));
        Assert.True(Experimental.Enabled(Experimental.GraphicsAmd, "all"));
        Assert.False(Experimental.Enabled(Experimental.GraphicsAmd, "graphics-nvidia"));
    }
}
