using System.Globalization;
using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 F1 (F1-02; research 11 §6, 07 H.1 #2): drift and condition findings. Each is raised from a Mesura record and a fresh reading (the F0 drift model), never from a reading alone; each offers
/// only Undo of the run in Activity or a new plan; none writes. Fixtures: the NVIDIA variable-refresh set and an NVIDIA Base Profile value applied by the real engine on the in-memory Windows, the
/// AMD frame rate target, and a Windows graphics token.
/// </summary>
public sealed class DriftFindingTests
{
    private static GpuFeatureReading Nvidia(string? state, string? driver = "32.0.15.6636") =>
        new(GpuAvailability.Available, "NVIDIA GeForce RTX 3080", 0, true, null, null, null, GpuTarget.Gaming, null, state, null, null, driver, driver is null ? null : "10DE:2206 rev A1");

    private static FakeWindows NvidiaPc()
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) };
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent");
        pc.GpuValues["nvidia frame-limit"] = Nvidia("absent");
        pc.GpuValues["nvidia vsync"] = Nvidia("user:138888888");
        return pc;
    }

    private static int _clock;

    private static SetupRun Run(WindowsOpOutcome outcome, string operation = "windows-apply")
    {
        var at = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc).AddMinutes(Interlocked.Increment(ref _clock));
        return SetupRun.Create(SetupRun.NewId(at, operation), operation, null, SetupRun.Stamp(at), SetupRun.Stamp(at.AddSeconds(1)), [], [], [outcome]);
    }

    private static SetupRun Apply(FakeWindows pc, string id) =>
        Run(HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById(id)!], TestContext.Current.CancellationToken, new MemoryJournal()).Single());

    private static IReadOnlyList<DriftFinding> Read(FakeWindows pc, params SetupRun[] runs)
    {
        var writes = pc.Writes.Count;
        var findings = DriftFindings.From(runs, pc, WindowsCatalog.Default);
        Assert.Equal(writes, pc.Writes.Count); // reading findings never writes
        return findings;
    }

    [Fact]
    public void A_set_still_as_mesura_left_it_raises_nothing_and_neither_does_a_reading_without_a_record()
    {
        var pc = NvidiaPc();
        var set = Apply(pc, "gpu.nvidia-vrr-set");

        Assert.Empty(Read(pc, set));
        Assert.Empty(Read(pc)); // the same PC with no Mesura record: no finding, whatever it reads

        // A value set outside Mesura, and no run of Mesura's ever touched: still nothing.
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:3");
        Assert.Empty(Read(pc, set));
    }

    [Fact]
    public void The_refresh_rate_changed_so_the_cap_no_longer_matches_and_it_offers_a_new_plan_or_undo()
    {
        var pc = NvidiaPc();
        var set = Apply(pc, "gpu.nvidia-vrr-set");
        pc.DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId, 240);

        var finding = Assert.Single(Read(pc, set));

        Assert.Equal(DriftFindings.LimitMismatch, finding.Code);
        Assert.Equal([DriftOffer.Replan, DriftOffer.UndoRun], finding.Offers);
        Assert.Equal(set.Id, finding.RunId);
        Assert.Equal("nvidia frame-limit", Assert.Single(finding.Drifts).Change.Name);
    }

    [Fact]
    public void A_second_display_and_variable_refresh_switched_off_each_offer_undo_of_the_set_once_for_both_halves()
    {
        var pc = NvidiaPc();
        var set = Apply(pc, "gpu.nvidia-vrr-set");

        pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] };
        var second = Assert.Single(Read(pc, set));
        Assert.Equal(DriftFindings.SecondDisplay, second.Code);
        Assert.Equal([DriftOffer.UndoRun], second.Offers);
        Assert.Equal(2, second.Drifts.Count); // the frame limit and V-Sync: one finding for the set

        pc.DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Vrr = SyncFixtures.Vrr("NVIDIA", (@"\\.\DISPLAY1", true, false)) };
        var off = Assert.Single(Read(pc, set));
        Assert.Equal(DriftFindings.VrrOff, off.Code);
        Assert.Equal([DriftOffer.UndoRun], off.Offers);

        // Variable refresh that can't be read now is not "switched off": no finding is raised on it.
        pc.DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) with { Vrr = null, VrrProblem = "not read" };
        Assert.Empty(Read(pc, set));
    }

    [Fact]
    public void The_display_moving_to_another_adapter_is_a_condition_finding()
    {
        var pc = NvidiaPc();
        var set = Apply(pc, "gpu.nvidia-vrr-set");
        pc.DisplaySync = new DisplaySyncFacts(SyncFixtures.Hybrid(GpuRoles.NvidiaVendorId), [SyncFixtures.Display(luid: SyncFixtures.OtherLuid)], null,
            SyncFixtures.Vrr("NVIDIA", (@"\\.\DISPLAY1", true, true)), null);

        Assert.Contains(Read(pc, set), f => f.Code == DriftFindings.ConditionsChanged && f.Offers.SequenceEqual([DriftOffer.UndoRun]));
    }

    [Theory]
    [InlineData("user:3", "32.0.15.6636", DriftFindings.Changed)]
    [InlineData("absent", "32.0.15.6636", DriftFindings.BackToBefore)]
    [InlineData("absent", null, DriftFindings.BackToBefore)]
    [InlineData("absent", "32.0.15.7247", DriftFindings.LikelyReset)]
    public void Mesura_set_x_now_y_and_a_reset_after_a_driver_change_offer_a_new_plan_only(string now, string? driver, string code)
    {
        var pc = NvidiaPc();
        var run = Apply(pc, "gpu.nvidia-power-max");
        pc.GpuValues["nvidia power-mode"] = Nvidia(now, driver);

        var finding = Assert.Single(Read(pc, run));

        Assert.Equal(code, finding.Code);
        Assert.Equal([DriftOffer.Replan], finding.Offers); // Undo would leave a value changed since alone, so it isn't offered
        Assert.Contains("Nothing is changed on its own", finding.English, StringComparison.Ordinal);
        Assert.Equal(code == DriftFindings.LikelyReset, finding.English.Contains("likely reset", StringComparison.Ordinal));
        Assert.Equal(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default).Single().State, finding.Drifts[0].State); // the same state Activity and history show
    }

    [Theory]
    [InlineData("unreadable")]
    [InlineData("no-adapter")]
    [InlineData("unsupported")]
    public void What_cant_be_read_or_no_longer_applies_is_no_finding(string kind)
    {
        var pc = NvidiaPc();
        var run = Apply(pc, "gpu.nvidia-power-max");
        pc.GpuValues["nvidia power-mode"] = kind switch
        {
            "unreadable" => GpuFeatureReading.None(GpuAvailability.Unreadable, "NVAPI could not be read."),
            "no-adapter" => GpuFeatureReading.None(GpuAvailability.NoAdapter),
            _ => Nvidia("user:1") with { Supported = false },
        };

        Assert.Empty(Read(pc, run));
    }

    [Fact]
    public void A_setting_mesura_put_back_is_not_mesuras_any_more_and_a_later_apply_owns_it_again()
    {
        var pc = NvidiaPc();
        var applied = Apply(pc, "gpu.nvidia-power-max");
        var undo = Run(HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert(applied.WindowsSteps, new MemoryJournal()).Single(), "windows-revert");
        Assert.Equal(WindowsOpStatus.Reverted, undo.WindowsSteps.Single().Status);
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:3");

        Assert.Empty(DriftFindings.Owned([applied, undo]));
        Assert.Empty(Read(pc, applied, undo));

        pc.GpuValues["nvidia power-mode"] = Nvidia("absent");
        var again = Apply(pc, "gpu.nvidia-power-max");
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:3");
        var finding = Assert.Single(Read(pc, again, undo, applied)); // any order: the newest run decides
        Assert.Equal(again.Id, finding.RunId);
    }

    [Fact]
    public void An_amd_frame_rate_target_and_a_windows_token_raise_the_same_findings()
    {
        var amd = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId) };
        amd.GpuValues["amd frtc"] = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, null, null, null, GpuTarget.Gaming, null, "off");
        var frtc = Apply(amd, "gpu.amd-frtc-vrr-cap");
        amd.DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId, 120);
        Assert.Equal(DriftFindings.LimitMismatch, Assert.Single(Read(amd, frtc)).Code);

        const string value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";
        var pc = new FakeWindows();
        pc.Registry[value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        var token = Apply(pc, "display.windowed-optimizations-on");
        pc.Registry[value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        Assert.Equal(DriftFindings.BackToBefore, Assert.Single(Read(pc, token)).Code);
        pc.Unreadable.Add(value);
        Assert.Empty(Read(pc, token));
    }

    [Fact]
    public void Every_finding_offers_only_undo_or_a_new_plan()
    {
        foreach (var code in DriftFindings.Codes)
        {
            var offers = DriftFindings.OffersOf(code);
            Assert.NotEmpty(offers);
            Assert.All(offers, o => Assert.True(o is DriftOffer.UndoRun or DriftOffer.Replan));
        }

        Assert.Equal(2, Enum.GetValues<DriftOffer>().Length);
    }

    [Fact]
    public void The_findings_carry_the_runs_time()
    {
        var pc = NvidiaPc();
        var run = Apply(pc, "gpu.nvidia-power-max");
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:3");

        var finding = Assert.Single(Read(pc, run));
        Assert.Equal(DateTimeOffset.Parse(run.StartedUtc, CultureInfo.InvariantCulture), finding.RunStarted);
    }
}

/// <summary>
/// 1.0 F1 (F1-01, F1-03, F1-04): variable refresh that the driver calls possible without saying whether it is on is not "off" and raises nothing; NVIDIA's Base Profile V-Sync forced off is a
/// finding for that value only; a missing Windows graphics token is Windows' default, named only on the build where it was observed, and the stored value is kept for the details.
/// </summary>
public sealed class GraphicsFactsF1Tests
{
    private static GpuRoleAssessment NvidiaRoles() =>
        GpuRoles.Assess([new GpuAdapterFact("N", "NVIDIA GeForce RTX 4070", GpuRoles.NvidiaVendorId, 0x2786, 0xA1, false, true, "32.0.15.6636", 12UL << 30)], null, ["N"]);

    [Fact]
    public void Possible_with_its_state_unreported_is_its_own_state_never_off_and_never_a_finding()
    {
        var assessment = DisplayVrr.Assess([
            new VrrDisplayFact("NVIDIA", 0, "Unreported", @"\\.\DISPLAY1", 144, true, null, "vrrEnabled not in the report"),
            new VrrDisplayFact("AMD", 0, "Off", null, 165, true, false, null),
        ]);

        var unreported = assessment.Displays[0];
        Assert.Equal(VrrState.PossibleStateUnknown, unreported.State);
        Assert.DoesNotContain("it is off", unreported.Explanation, StringComparison.Ordinal);
        Assert.Contains("isn't taken as off", unreported.Explanation, StringComparison.Ordinal);
        Assert.Null(unreported.Action);
        Assert.Equal(VrrState.CanEnable, assessment.Displays[1].State);
        Assert.Contains("1 that can turn it on", assessment.Summary, StringComparison.Ordinal);
        Assert.Contains("1 unknown", assessment.Summary, StringComparison.Ordinal);

        var findings = GraphicsOverviewBuilder.Build(NvidiaRoles(), [], new GraphicsVrr(assessment, []), null, RegistryReading.Missing).Findings;
        var finding = Assert.Single(findings);
        Assert.Equal(GraphicsOverviewBuilder.FindingVrrCanEnable, finding.Code);
        Assert.Equal(["Off", "AMD"], finding.Values); // only the display the driver reports off

        var onlyUnreported = DisplayVrr.Assess([new VrrDisplayFact("NVIDIA", 0, "Unreported", null, 144, true, null, null)]);
        Assert.Empty(GraphicsOverviewBuilder.Build(NvidiaRoles(), [], new GraphicsVrr(onlyUnreported, []), null, RegistryReading.Missing).Findings);
    }

    public static TheoryData<string> NotForcedOff => new() { "unread", "PASSIVE", "FORCEON", "FLIPINTERVAL2", "FLIPINTERVAL3", "FLIPINTERVAL4", "VIRTUAL" };

    [Fact]
    public void Base_profile_vsync_forced_off_is_a_finding_from_any_source()
    {
        var finding = Assert.Single(GraphicsOverviewBuilder.Build(NvidiaRoles(), [], new GraphicsVrr(null, []), null, RegistryReading.Missing, nvidiaBaseVsync: DrsSettings.VerticalSync.Named["FORCEOFF"]).Findings);

        Assert.Equal(GraphicsOverviewBuilder.FindingNvidiaVsyncForcedOff, finding.Code);
        Assert.Empty(finding.Values);
        Assert.Contains("Mesura doesn't change it", finding.English, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NotForcedOff))]
    public void No_other_vsync_value_and_no_unread_one_raises_it(string named)
    {
        uint? value = named == "unread" ? null : DrsSettings.VerticalSync.Named[named];
        Assert.DoesNotContain(GraphicsOverviewBuilder.Build(NvidiaRoles(), [], new GraphicsVrr(null, []), null, RegistryReading.Missing, nvidiaBaseVsync: value).Findings,
            f => f.Code == GraphicsOverviewBuilder.FindingNvidiaVsyncForcedOff);
        Assert.DoesNotContain(GraphicsOverviewBuilder.Build(NvidiaRoles(), [], new GraphicsVrr(null, []), null, RegistryReading.Missing, nvidiaBaseVsync: 0).Findings,
            f => f.Code == GraphicsOverviewBuilder.FindingNvidiaVsyncForcedOff);
    }

    [Theory]
    [InlineData(26200, 9457, WindowsGraphicsToken.DefaultOn)]   // the build where Windows' default was observed (HW-W1-2)
    [InlineData(26200, 9460, WindowsGraphicsToken.NotSet)]      // another update revision: default not known
    [InlineData(22631, 4890, WindowsGraphicsToken.NotSet)]
    [InlineData(19045, 5737, WindowsGraphicsToken.NotSet)]
    public void A_missing_token_is_windows_default_named_only_on_the_observed_build_and_the_stored_value_is_kept(int build, int revision, WindowsGraphicsToken expected)
    {
        var absent = GraphicsOverviewBuilder.Windows(null, new RegistryReading(true, true, RegistryKind.String, "AutoHDREnable=1;"), build, revision);
        Assert.Equal(expected, absent.WindowedOptimizations);
        Assert.Equal("AutoHDREnable=1;", absent.Raw);

        var none = GraphicsOverviewBuilder.Windows(null, RegistryReading.Missing, build, revision);
        Assert.Equal(expected, none.WindowedOptimizations);
        Assert.Null(none.Raw);

        // Only the windowed-optimizations default was observed: the others stay "not known" on every build.
        Assert.Equal(WindowsGraphicsToken.NotSet, none.VariableRefreshRate);
        Assert.Equal(WindowsGraphicsToken.NotSet, none.AutoHdr);
    }
}
