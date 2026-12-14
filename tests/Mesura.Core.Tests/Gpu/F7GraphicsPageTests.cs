using Mesura.Core.Facts;
using Mesura.Core.GpuControl;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.GpuRoleRule;

/// <summary>
/// 1.0 F7 (F7-01, F7-02): the Graphics page's groups and what it may offer, and the Steam games its per-game section starts from. Models only; nothing reads or writes the PC.
/// </summary>
public sealed class F7GraphicsPageTests
{
    private static IEnumerable<WindowsOperation> GraphicsOperations(WindowsCatalog catalog) =>
        catalog.Operations.Where(o => string.Equals(o.Category, GraphicsFunctions.Category, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Every_graphics_operation_of_the_full_catalog_has_exactly_one_function_or_is_named_as_not_on_the_page_and_no_other_id_has_one()
    {
        // The full catalog, and the shipped one for the guided entry a released writer replaces (display.graphics-defaults is listed only while its replacements are held back).
        var all = GraphicsOperations(WindowsCatalog.Full).Concat(GraphicsOperations(WindowsCatalog.Default)).Select(o => o.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.All(GraphicsFunctions.NotOnPage, id => Assert.Contains(id, all));
        Assert.All(GraphicsFunctions.NotOnPage, id => Assert.Null(GraphicsFunctions.Of(id)));
        var graphics = all.Except(GraphicsFunctions.NotOnPage).ToList();

        Assert.NotEmpty(graphics);
        Assert.All(graphics, id => Assert.NotNull(GraphicsFunctions.Of(id)));
        Assert.Equal(graphics.Order(StringComparer.Ordinal), GraphicsFunctions.Ids.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void There_is_no_image_quality_or_frame_generation_group_OD_4()
    {
        Assert.Equal(["LatencyAndFrames", "SyncAndVrr", "PerformanceAndPower", "CacheAndDriver", "Windows"], Enum.GetNames<GraphicsFunction>());
        Assert.DoesNotContain(GraphicsFunctions.Ids, id => id.Contains("hdr", StringComparison.OrdinalIgnoreCase) || id.Contains("frame-gen", StringComparison.OrdinalIgnoreCase)
            || id.Contains("sharpen", StringComparison.OrdinalIgnoreCase) || id.Contains("dlss", StringComparison.OrdinalIgnoreCase) || id.Contains("fsr", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void With_every_switch_off_no_held_back_operation_is_offered_even_from_the_full_catalog()
    {
        // Tests run with every experimental switch off: the page's own check removes each held-back operation even when the catalog given still has it.
        var offered = GraphicsFunctions.Offered(WindowsCatalog.Full, WindowsCatalog.IsHeldBack).Select(o => o.Id).ToList();

        Assert.DoesNotContain(offered, WindowsCatalog.IsHeldBack);
        Assert.All(WindowsCatalog.WithheldIds.Where(id => GraphicsFunctions.Of(id) is not null), id => Assert.DoesNotContain(id, offered));
        Assert.DoesNotContain("gpu.amd-anti-lag-on", offered);     // F5-02 (D1): validated in 0.6 only, held back until HW-A1 passes for this version's write
        Assert.Contains("gpu.hardware-scheduling-on", offered);    // a Windows setting, not a driver writer
        Assert.DoesNotContain("display.graphics-defaults", offered); // an observation: shown, never offered
    }

    [Fact]
    public void A_switch_turned_on_offers_its_operation_and_the_default_catalog_offers_the_same_as_the_full_one_with_its_own_check()
    {
        var full = GraphicsFunctions.Offered(WindowsCatalog.Full, _ => false).Select(o => o.Id).ToList();
        var shipped = GraphicsFunctions.Offered(WindowsCatalog.Default, WindowsCatalog.IsHeldBack).Select(o => o.Id).ToList();

        Assert.Contains("gpu.nvidia-power-max", full);
        Assert.Equal(GraphicsFunctions.Offered(WindowsCatalog.Full, WindowsCatalog.IsHeldBack).Select(o => o.Id), shipped);
    }

    [Fact]
    public void Only_nvidia_power_max_and_low_latency_carry_the_OD_6_power_warning()
    {
        Assert.Equal(["gpu.nvidia-low-latency-on", "gpu.nvidia-power-max"], GraphicsFunctions.Ids.Where(GraphicsFunctions.HasPowerNotice).Order(StringComparer.Ordinal));
    }

    private static Fact<T> Known<T>(T value) => Fact.Observed(value, Basis.Authoritative, "/test");

    private static Fact<T> Gap<T>() => Fact.Missing<T>(FactGap.NotPresent, "test", "/test");

    private static SteamAppFacts App(int id, string? name, string? folder) =>
        new(Known(id), name is null ? Gap<string>() : Known(name), folder is null ? Gap<string>() : Known(folder), Known(1UL));

    [Fact]
    public void The_steam_games_are_named_apps_in_their_libraries_common_folder_by_name_without_the_redistributables()
    {
        var library = new SteamLibraryFacts("L0", Known(@"%USERPROFILE%\Steam"), Known(true), Known(true), Known<IReadOnlyList<SteamAppFacts>>(
        [
            App(20, "Zeta", "Zeta Game"),
            App(SteamGameList.RedistributablesAppId, "Steamworks Common Redistributables", "Steamworks Shared"),
            App(30, null, "Unnamed"),
            App(40, "Alpha", null),
            App(50, "Escape", @"..\..\Windows"),
            App(10, "alpha two", "AlphaTwo"),
        ]));
        var steam = new SteamFacts(Known(SteamRegistration.Registered), Known(@"%USERPROFILE%\Steam"), Known<IReadOnlyList<SteamLibraryFacts>>([library]));

        var games = SteamGameList.From(steam, @"C:\Users\Someone");

        Assert.Equal(["alpha two", "Zeta"], games.Select(g => g.Name));
        Assert.Equal(@"C:\Users\Someone\Steam\steamapps\common\Zeta Game", games[1].Folder);
        Assert.Equal("Zeta", games[1].ToString());
    }

    [Fact]
    public void Unread_steam_libraries_give_no_games_rather_than_a_guess()
    {
        var steam = new SteamFacts(Gap<SteamRegistration>(), Gap<string>(), Gap<IReadOnlyList<SteamLibraryFacts>>());

        Assert.Empty(SteamGameList.From(steam, @"C:\Users\Someone"));
    }
}
