using Mesura.Core.Facts;
using Mesura.Core.GpuControl;
using Mesura.Core.Raw;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.GpuRoleRule;

/// <summary>
/// The read-only Graphics page's facts (1.0 P1): displays with the adapter driving them and the highest refresh Windows offers, Windows' graphics settings read strictly from their token string, and
/// findings that are only what the facts show. Models only: no real display, driver or hybrid.
/// </summary>
public sealed class GraphicsOverviewTests
{
    private static GpuAdapterFact Gpu(string luid, string name, int vendor, bool integrated) => new(luid, name, vendor, 0x1000, 0, integrated, true, "1.0", 0);

    private static readonly GpuAdapterFact Intel = Gpu("I", "Intel(R) UHD Graphics 770", GpuRoles.IntelVendorId, integrated: true);
    private static readonly GpuAdapterFact Nvidia = Gpu("N", "NVIDIA GeForce RTX 4070", GpuRoles.NvidiaVendorId, integrated: false);

    private static GraphicsVrr NoVrr => new(null, ["The command line could not be run."]);

    [Fact]
    public void A_monitor_on_the_igpu_of_a_desktop_whose_games_run_on_the_card_is_a_finding_and_so_is_a_refresh_below_the_highest()
    {
        var roles = GpuRoles.Assess([Intel, Nvidia], ["N", "I"], ["I"]);
        var monitor = new GraphicsDisplay("I", "DELL S2721DGF", Internal: false, new RefreshRate(60000, 1000), 165);

        var overview = GraphicsOverviewBuilder.Build(roles, [monitor], NoVrr, "enabled", RegistryReading.Missing);

        Assert.Contains(overview.Findings, f => f.Code == GraphicsOverviewBuilder.FindingDisplayNotOnGamingGpu && f.Values.SequenceEqual(["DELL S2721DGF", "Intel(R) UHD Graphics 770", "NVIDIA GeForce RTX 4070"]));
        Assert.Contains(overview.Findings, f => f.Code == GraphicsOverviewBuilder.FindingRefreshBelowMax && f.Values.SequenceEqual(["DELL S2721DGF", "60", "165"]));
        Assert.Same(Intel, overview.AdapterOf(monitor)!.Adapter);
    }

    [Fact]
    public void A_built_in_panel_on_the_igpu_of_a_laptop_is_no_finding_even_below_its_highest_refresh_and_an_external_one_at_its_highest_is_none_either()
    {
        var roles = GpuRoles.Assess([Intel, Nvidia], ["N", "I"], ["I", "N"]);

        // A laptop panel runs at 60 Hz on battery on purpose; the facts here can't tell that from a mistake, so nothing is said.
        var panel = new GraphicsDisplay("I", "Built-in panel", Internal: true, new RefreshRate(60, 1), 144);
        var monitor = new GraphicsDisplay("N", "Monitor", Internal: false, new RefreshRate(143999, 1000), 144);   // 143.999 is not below 144 by more than 1 %

        Assert.Empty(GraphicsOverviewBuilder.Build(roles, [panel, monitor], NoVrr, null, RegistryReading.Missing).Findings);
    }

    [Fact]
    public void No_display_finding_is_made_when_the_gaming_gpu_is_unknown_but_the_unknown_itself_is_one()
    {
        var roles = GpuRoles.Assess([Intel, Nvidia], null, ["I"]);
        var monitor = new GraphicsDisplay("I", "Monitor", Internal: false, new RefreshRate(144, 1), 144);

        var findings = GraphicsOverviewBuilder.Build(roles, [monitor], NoVrr, null, RegistryReading.Missing).Findings;

        Assert.Equal([GraphicsOverviewBuilder.FindingGamingGpuUnknown], findings.Select(f => f.Code));
    }

    [Fact]
    public void A_display_whose_driver_says_variable_refresh_is_possible_and_off_is_a_finding_and_one_already_on_is_not()
    {
        var roles = GpuRoles.Assess([Nvidia], null, ["N"]);
        var vrr = new GraphicsVrr(DisplayVrr.Assess([
            new VrrDisplayFact("NVIDIA", 0, "Off Monitor", null, 144, true, false, null),
            new VrrDisplayFact("NVIDIA", 1, "On Monitor", null, 165, true, true, null),
            new VrrDisplayFact("AMD", 0, "Unknown Monitor", null, 60, null, null, "no answer"),
        ]), []);

        var findings = GraphicsOverviewBuilder.Build(roles, [], vrr, null, RegistryReading.Missing).Findings;

        var finding = Assert.Single(findings);
        Assert.Equal(GraphicsOverviewBuilder.FindingVrrCanEnable, finding.Code);
        Assert.Equal(["Off Monitor", "NVIDIA"], finding.Values);
    }

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;", WindowsGraphicsToken.On, WindowsGraphicsToken.Off, WindowsGraphicsToken.NotSet)]
    [InlineData("AutoHDREnable=1;FutureToken=abc;", WindowsGraphicsToken.NotSet, WindowsGraphicsToken.NotSet, WindowsGraphicsToken.On)]
    [InlineData("swapeffectupgradeenable=0", WindowsGraphicsToken.Off, WindowsGraphicsToken.NotSet, WindowsGraphicsToken.NotSet)]
    [InlineData("SwapEffectUpgradeEnable=2;", WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.NotSet, WindowsGraphicsToken.NotSet)]
    [InlineData("garbage", WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized)]
    [InlineData("A=1;A=2;", WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized)]
    [InlineData("A=1=2;", WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized)]
    [InlineData("A B=1;", WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized, WindowsGraphicsToken.Unrecognized)]
    [InlineData("", WindowsGraphicsToken.NotSet, WindowsGraphicsToken.NotSet, WindowsGraphicsToken.NotSet)]
    public void Windows_graphics_settings_are_read_strictly_from_their_token_string(string raw, WindowsGraphicsToken windowed, WindowsGraphicsToken vrr, WindowsGraphicsToken hdr)
    {
        var facts = GraphicsOverviewBuilder.Windows("enabled", new RegistryReading(true, true, RegistryKind.String, raw));

        Assert.Equal((windowed, vrr, hdr), (facts.WindowedOptimizations, facts.VariableRefreshRate, facts.AutoHdr));
        Assert.Equal("enabled", facts.Scheduling);
    }

    [Fact]
    public void An_absent_value_is_not_set_an_unreadable_one_is_unreadable_and_a_value_of_another_type_is_not_interpreted()
    {
        Assert.Equal(WindowsGraphicsToken.NotSet, GraphicsOverviewBuilder.Windows(null, RegistryReading.Missing).AutoHdr);
        Assert.Equal(WindowsGraphicsToken.Unreadable, GraphicsOverviewBuilder.Windows(null, RegistryReading.Failed).AutoHdr);
        Assert.Equal(WindowsGraphicsToken.Unreadable, GraphicsOverviewBuilder.Windows(null, null).WindowedOptimizations);
        Assert.Equal(WindowsGraphicsToken.Unrecognized, GraphicsOverviewBuilder.Windows(null, new RegistryReading(true, true, RegistryKind.DWord, "1")).VariableRefreshRate);
    }

    [Fact]
    public void A_raw_display_output_becomes_its_refresh_and_the_highest_progressive_refresh_offered_at_its_resolution()
    {
        var output = new DisplayOutput("I", "0", "1", Reading.Known(@"\\.\DISPLAY1"), Reading.Known(ConnectionKind.DisplayPort), Reading.Known(new Resolution(2560, 1440)),
            Reading.Known(new Rational(59951, 1000)), Reading.Known(new Rational(59951, 1000)), Reading.Known("Monitor"), Reading.Known("path"),
            Reading.Known<IReadOnlyList<DisplayMode>>([new(2560, 1440, 60, false), new(2560, 1440, 144, false), new(2560, 1440, 240, true), new(1920, 1080, 240, false)]));

        var display = GraphicsOverviewBuilder.Display(output);

        Assert.Equal(144, display.HighestOfferedHz);   // the interlaced 240 and the other resolution don't count
        Assert.False(display.Internal);
        Assert.Equal(new RefreshRate(59951, 1000), display.Refresh);
        Assert.Equal("I", display.AdapterLuid);

        var builtIn = GraphicsOverviewBuilder.Display(new DisplayOutput("I", "0", "1", Reading.Known("x"), Reading.Known(ConnectionKind.DisplayPortEmbedded),
            Reading.Missing<Resolution>(MissingReason.NotPresent, "no"), Reading.Known(new Rational(60, 0)), Reading.Missing<Rational>(MissingReason.NotPresent, "no"),
            Reading.Missing<string>(MissingReason.NotPresent, "no"), Reading.Missing<string>(MissingReason.NotPresent, "no"), Reading.Missing<IReadOnlyList<DisplayMode>>(MissingReason.NotPresent, "no")));
        Assert.True(builtIn.Internal);
        Assert.Null(builtIn.Refresh);            // a zero denominator is not a rate
        Assert.Null(builtIn.HighestOfferedHz);
        Assert.Null(builtIn.Name);
    }

    [Fact]
    public void The_overview_holds_readings_only()
    {
        // Read only by construction: no member of the page's model is a command, an operation or a writer.
        var types = new[] { typeof(GraphicsOverview), typeof(GraphicsDisplay), typeof(WindowsGraphicsFacts), typeof(GraphicsFinding), typeof(GraphicsVrr), typeof(GpuRoleAssessment), typeof(GpuRoleEntry), typeof(GpuAdapterFact) };
        foreach (var type in types)
        {
            Assert.All(type.GetProperties(), p => Assert.False(
                typeof(System.Windows.Input.ICommand).IsAssignableFrom(p.PropertyType) || typeof(WindowsOperation).IsAssignableFrom(p.PropertyType) || typeof(IWindowsWriter).IsAssignableFrom(p.PropertyType),
                $"{type.Name}.{p.Name}"));
        }

        Assert.All(GraphicsOverviewBuilder.FindingCodes, code => Assert.Matches("^[a-z-]+$", code));
    }
}
