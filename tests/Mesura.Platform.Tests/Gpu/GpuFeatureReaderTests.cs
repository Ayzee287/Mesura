using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Gpu.Adlx;
using Mesura.Platform.Windows.Windows;

namespace Mesura.Platform.Tests.Gpu;

/// <summary>
/// What the engine is told about Anti-Lag from an ADLX report (0.6) and, since 1.0 P1, which GPU that is: the reading is for the GPU games run on, chosen by its PCI identity, and says so when games run
/// on another adapter or that can't be established (G-01). The reports come from the fake ADLX with the real ABI and the roles are models: no real GPU and no real hybrid is involved.
/// </summary>
[Collection("fake-adlx")]
public sealed class GpuFeatureReaderTests
{
    private static FakeGpu Radeon(string name, bool supported, bool on, int level = 0, string device = "7550")
    {
        var gpu = new FakeGpu { Name = name, AntiLagLevel = level, DeviceId = device };
        gpu.Features["antilag"] = new FakeFeature(Enabled: on, Supported: supported);
        return gpu;
    }

    private static GpuAdapterFact Adapter(string luid, string name, int vendor, int device, bool integrated, int revision = 0xC0) =>
        new(luid, name, vendor, device, revision, integrated, Hardware: true, "1.0", integrated ? 512UL << 20 : 16UL << 30);

    /// <summary>A desktop whose only GPU is the Radeon the fake ADLX lists (1002:7550 rev C0).</summary>
    internal static GpuRoleAssessment RadeonDesktop() => GpuRoles.Assess([Adapter("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false)], null, ["A"]);

    /// <summary>The G-01 laptop's shape: a Radeon integrated GPU (1002:1636) and an NVIDIA GPU Windows ranks first for high performance.</summary>
    private static GpuRoleAssessment RadeonIgpuNvidiaDgpu() => GpuRoles.Assess(
        [Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x1636, integrated: true), Adapter("N", "NVIDIA GeForce RTX 3060 Laptop GPU", 0x10DE, 0x2560, integrated: false, revision: 0xA1)],
        ["N", "I"], ["I"]);

    private static GpuFeatureReading Read(GpuRoleAssessment roles, params FakeGpu[] gpus)
    {
        FakeAdlx.Reset(gpus);
        return GpuFeatureReader.FromReport(AmdGpuReader.Read(FakeAdlx.EntryPoints()), roles);
    }

    [Fact]
    public void The_reading_carries_the_switch_the_level_and_the_gpu_index_the_writer_needs()
    {
        var reading = Read(RadeonDesktop(), Radeon("AMD Radeon RX 9070 XT", supported: true, on: true));

        Assert.Equal(GpuAvailability.Available, reading.Availability);
        Assert.Equal("AMD Radeon RX 9070 XT", reading.GpuName);
        Assert.Equal(0, reading.GpuIndex);
        Assert.True(reading.Supported);
        Assert.True(reading.Enabled);
        Assert.Equal(0, reading.Level);
        Assert.Equal(GpuTarget.Gaming, reading.Target);
    }

    [Fact]
    public void The_gaming_radeon_is_chosen_by_its_pci_identity_not_by_its_place_in_the_driver_list()
    {
        // A Ryzen desktop: the processor's Radeon graphics (1002:164E) listed first by ADLX, the RX 7800 XT (1002:747E) that Windows ranks first for high performance second.
        var roles = GpuRoles.Assess(
            [Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x164E, integrated: true), Adapter("D", "AMD Radeon RX 7800 XT", 0x1002, 0x747E, integrated: false)],
            ["D", "I"], ["D"]);

        var reading = Read(roles, Radeon("AMD Radeon(TM) Graphics", supported: true, on: false, device: "164E"), Radeon("AMD Radeon RX 7800 XT", supported: true, on: false, device: "747E"));

        Assert.Equal("AMD Radeon RX 7800 XT", reading.GpuName);
        Assert.Equal(1, reading.GpuIndex);
        Assert.Equal(GpuTarget.Gaming, reading.Target);
    }

    [Fact]
    public void G01_a_radeon_integrated_gpu_beside_an_nvidia_card_is_read_but_said_not_to_be_the_gaming_gpu()
    {
        // The field PC of 2026-11-06 (ASUS ROG G513IM): ADLX sees only the Radeon iGPU. 0.9 read it as "the" Anti-Lag GPU and the plan said "unread" because the level isn't reported.
        FakeAdlx.Reset(Radeon("AMD Radeon(TM) Graphics", supported: true, on: true, device: "1636"));
        FakeAdlx.AntiLag1Available = false;   // the 2024 Renoir driver: no IADLX3DAntiLag1, so no level
        var reading = GpuFeatureReader.FromReport(AmdGpuReader.Read(FakeAdlx.EntryPoints()), RadeonIgpuNvidiaDgpu());

        Assert.Equal(GpuAvailability.Available, reading.Availability);
        Assert.Equal(GpuTarget.NotGaming, reading.Target);
        Assert.Contains("NVIDIA GeForce RTX 3060 Laptop GPU", reading.TargetNote, StringComparison.Ordinal);
        Assert.Equal("AMD Radeon(TM) Graphics", reading.GpuName);   // still read, so a change made before 1.0 can be checked and undone on the GPU it was made on
        Assert.True(reading.Enabled);
        Assert.Null(reading.Level);
    }

    [Theory]
    [InlineData("order-unread")]
    [InlineData("contradicts")]
    [InlineData("adapters-unread")]
    public void When_the_gaming_gpu_is_not_established_the_reading_says_unknown(string kind)
    {
        var igpu = Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x7550, integrated: true);
        var dgpu = Adapter("N", "NVIDIA GeForce RTX 4070", 0x10DE, 0x2786, integrated: false);
        var roles = kind switch
        {
            "order-unread" => GpuRoles.Assess([igpu, dgpu], null, ["I"]),
            "contradicts" => GpuRoles.Assess([igpu, dgpu], ["I", "N"], ["I"]),
            _ => GpuRoles.Assess(null, null, null, ["DXCore failed"]),
        };

        var reading = Read(roles, Radeon("AMD Radeon(TM) Graphics", supported: true, on: false));

        Assert.Equal(GpuTarget.Unknown, reading.Target);
        Assert.False(string.IsNullOrEmpty(reading.TargetNote));
    }

    [Fact]
    public void A_gaming_radeon_the_driver_does_not_list_or_lists_twice_is_not_guessed()
    {
        var desktop = RadeonDesktop();

        // ADLX lists another Radeon only: the gaming one isn't in its list.
        var missing = Read(desktop, Radeon("AMD Radeon RX 6600", supported: true, on: false, device: "73FF"));
        Assert.Equal(GpuTarget.Unknown, missing.Target);

        // Two identical cards: which ADLX GPU is Windows' gaming adapter can't be told from the PCI identity.
        var twice = Read(desktop, Radeon("AMD Radeon RX 9070 XT", supported: true, on: false), Radeon("AMD Radeon RX 9070 XT", supported: true, on: false));
        Assert.Equal(GpuTarget.Unknown, twice.Target);
    }

    private static AmdGpuReport Ids(string? vendor, string? device, string? revision, string? pnp = null) =>
        new(0, "GPU", vendor, device, revision, null, pnp, null, null, null, null, null, null,
            AmdFeature.Unknown, null, AmdFeature.Unknown, AmdFeature.Unknown, AmdFeature.Unknown, AmdFeature.Unknown, AmdFeature.Unknown, AmdFeature.Unknown, null, null,
            AmdFeature.Unknown, null, AmdFeature.Unknown, null, null, []);

    /// <summary>The RX 9070 XT the owner validated in 0.6 as Windows lists it (DXCore: 1002:7550 rev C0).</summary>
    private static GpuAdapterFact Rx9070Xt => Adapter("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, integrated: false);

    [Theory]
    [InlineData("1002", "7550", "C0", null, true)]          // ADLX's documented form (ISystem.h: four hexadecimal digits; AMD's SDK test expects VendorId() == "1002")
    [InlineData("0x1002", "0x7550", "0xc0", null, true)]    // a 0x prefix and lower case are the same numbers
    [InlineData(" 1002 ", "7550", "C0", null, true)]
    [InlineData("1002", "7550", null, null, true)]           // a revision ADLX doesn't give isn't held against it
    [InlineData("1002", "7550", "C1", null, false)]          // another revision of the chip
    [InlineData("1002", "7551", "C0", null, false)]
    [InlineData("10DE", "7550", "C0", null, false)]
    [InlineData("AMD", "7550", "C0", null, false)]           // not hexadecimal: never a match, never read as a number
    [InlineData("1002", "7550G", "C0", null, false)]
    [InlineData("10020", "7550", "C0", null, false)]         // more digits than an id has
    [InlineData("4098", "30032", "192", null, false)]        // the same ids in decimal are not read as hexadecimal
    [InlineData(null, "7550", "C0", null, false)]
    [InlineData(null, null, null, @"PCI\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C0\6&2C2B0E5F&0&00000019", true)]   // no ids: the PnP string gives the identity
    [InlineData("garbage", "", null, @"PCI\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C0", true)]
    [InlineData("1002", "7550", null, @"PCI\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C1", false)]   // the PnP revision fills in a missing one, and here it differs
    [InlineData("1002", "7550", "C0", @"PCI\VEN_1002&DEV_7480&SUBSYS_24161002&REV_C0", false)]   // ids and PnP string disagree: neither is trusted
    [InlineData(null, null, null, @"PCI\VEN_1002", false)]
    public void An_adlx_gpu_matches_a_windows_adapter_only_on_the_same_pci_vendor_device_and_revision(string? vendor, string? device, string? revision, string? pnp, bool same)
    {
        Assert.Equal(same, AmdGpuIdentity.Matches(Ids(vendor, device, revision, pnp), Rx9070Xt));
    }

    [Fact]
    public void The_report_carries_the_frame_rate_target_value_and_the_identity_reads_the_same_from_loose_ids()
    {
        FakeAdlx.Reset(Radeon("AMD Radeon RX 9070 XT", supported: true, on: false));

        var report = AmdGpuReader.Read(FakeAdlx.EntryPoints());

        Assert.Equal(120, Assert.Single(report.Gpus).FrameRateTargetFps);   // 1.0 P4: IADLX3DFrameRateTargetControl::GetFPS, read only
        Assert.Equal(0, FakeAdlx.UnexpectedCalls);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal(AmdGpuIdentity.Of(report.Gpus[0], out _), AmdGpuIdentity.Of("1002", "7550", "C0", report.Gpus[0].PnpString, out _));
        Assert.True(AmdGpuIdentity.Matches(AmdGpuIdentity.Of("1002", "7550", "C0", null, out _), Rx9070Xt));
        Assert.False(AmdGpuIdentity.Matches((AmdPciIdentity?)null, Rx9070Xt));
    }

    [Fact]
    public void An_identity_says_where_it_came_from_and_why_it_could_not_be_read()
    {
        Assert.Equal("1002:7550 rev C0 (from ids)", AmdGpuIdentity.Of(Ids("1002", "7550", "C0", @"PCI\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C0\6&1"), out _)!.ToString());
        Assert.Equal("1002:7550 rev C0 (from pnp)", AmdGpuIdentity.Of(Ids(null, null, null, @"PCI\VEN_1002&DEV_7550&REV_C0"), out _)!.ToString());

        Assert.Null(AmdGpuIdentity.Of(Ids("1002", "7550", "C0", @"PCI\VEN_1002&DEV_7480"), out var disagree));
        Assert.Contains("disagree", disagree, StringComparison.Ordinal);
        Assert.Null(AmdGpuIdentity.Of(Ids(null, "x", null), out var none));
        Assert.Contains("no usable PCI identity", none, StringComparison.Ordinal);

        // The window and the command line never print the device's instance part.
        Assert.Equal(@"PCI\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C0", AmdGpuIdentity.WithoutInstance(@"PCI\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C0\6&2C2B0E5F&0&00000019"));
        Assert.Equal(@"PCI\VEN_1002&DEV_7550", AmdGpuIdentity.WithoutInstance(@"PCI\VEN_1002&DEV_7550"));
        Assert.Null(AmdGpuIdentity.WithoutInstance(null));
    }

    [Fact]
    public void The_rx_9070_xt_desktop_through_the_report_the_command_line_prints_is_the_gaming_gpu_and_its_reading_is_for_it()
    {
        // The whole window route on a model of the owner's desktop: ADLX report -> JSON printed by the command line -> parsed -> matched to Windows' only hardware adapter.
        FakeAdlx.Reset(Radeon("AMD Radeon RX 9070 XT", supported: true, on: false));
        var printed = AmdCommandLine.ToJson(AmdGpuReader.Read(FakeAdlx.EntryPoints()));
        var reading = GpuFeatureReader.FromReport(AmdCommandLine.ParseReport(printed)!, GpuRoles.Assess([Rx9070Xt], null, ["A"]));

        Assert.Equal(GpuTarget.Gaming, reading.Target);
        Assert.Equal(0, reading.GpuIndex);
        Assert.Null(reading.TargetNote);
    }

    [Fact]
    public void A_gpu_that_offers_anti_lag_is_preferred_when_the_gaming_gpu_is_unknown_so_an_old_change_is_still_read_where_it_was_made()
    {
        var unknown = GpuRoles.Assess(null, null, null);
        var reading = Read(unknown, Radeon("AMD Radeon(TM) Graphics", supported: false, on: false), Radeon("AMD Radeon RX 7800 XT", supported: true, on: false, device: "747E"));

        Assert.Equal("AMD Radeon RX 7800 XT", reading.GpuName);
        Assert.Equal(1, reading.GpuIndex);
        Assert.True(reading.Supported);
        Assert.Equal(GpuTarget.Unknown, reading.Target);
    }

    [Fact]
    public void When_the_gaming_gpu_does_not_offer_it_the_reading_says_so_for_that_gpu()
    {
        var reading = Read(RadeonDesktop(), Radeon("AMD Radeon RX 9070 XT", supported: false, on: false));

        Assert.Equal(GpuAvailability.Available, reading.Availability);
        Assert.False(reading.Supported);
        Assert.Equal(GpuTarget.Gaming, reading.Target);
    }

    private sealed class Source(GpuFeatureReading? reading) : ISystemSettingSource
    {
        public int Asked { get; private set; }

        public string? Read(string kind, string name) => null;

        public GpuFeatureReading? ReadGpuFeature(string vendor, string feature)
        {
            Asked++;
            return reading;
        }

        public void Refresh()
        {
        }
    }

    [Fact]
    public void Outside_the_command_line_the_driver_is_asked_through_the_source_and_only_where_windows_lists_an_amd_adapter()
    {
        var radeon = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, false, 0, null, GpuTarget.Gaming);
        var source = new Source(radeon);

        Assert.Same(radeon, GpuFeatureReader.Read("amd", "antilag", source, () => true));
        Assert.Equal(1, source.Asked);

        // No AMD adapter: the driver library is not asked at all, so a PC with only AMD's software installed never loads it.
        Assert.Equal(GpuAvailability.NoAdapter, GpuFeatureReader.Read("amd", "antilag", source, () => false)!.Availability);
        Assert.Equal(1, source.Asked);

        // Windows' adapter list unreadable, or no way to ask the command line: unreadable, never a state.
        Assert.Equal(GpuAvailability.Unreadable, GpuFeatureReader.Read("amd", "antilag", source, () => null)!.Availability);
        Assert.Equal(GpuAvailability.Unreadable, GpuFeatureReader.Read("amd", "antilag", null, () => true)!.Availability);

        // Only the settings Mesura writes exist (1.0 P6 added the other AMD settings and NVIDIA's Base Profile ones, GpuSetting.Allowed); anything else is not asked.
        Assert.Null(GpuFeatureReader.Read("amd", "chill", source, () => true));
        Assert.Null(GpuFeatureReader.Read("nvidia", "antilag", source, () => true));
        Assert.Null(GpuFeatureReader.Read("nvidia", "vrr-mode", source, () => true));
        Assert.Equal(1, source.Asked);
    }

    [Fact]
    public void A_report_printed_by_the_command_line_reads_back_into_the_same_reading()
    {
        FakeAdlx.Reset(Radeon("AMD Radeon RX 9070 XT", supported: true, on: true));
        var report = AmdGpuReader.Read(FakeAdlx.EntryPoints());

        var parsed = AmdCommandLine.ParseReport("Windows catalog: built-in (154 operations).\n" + AmdCommandLine.ToJson(report));

        Assert.NotNull(parsed);
        Assert.Equal(GpuFeatureReader.FromReport(report, RadeonDesktop()), GpuFeatureReader.FromReport(parsed!, RadeonDesktop()));
        Assert.Null(AmdCommandLine.ParseReport("not json at all"));
        Assert.Null(AmdCommandLine.ParseReport("{ \"broken\": "));
    }

    [Fact]
    public void A_driver_without_adlx_or_one_that_would_not_start_is_not_read_as_a_state()
    {
        FakeAdlx.Reset();
        FakeAdlx.InitializeResult = AdlxResult.AdlInitError;
        var notStarted = GpuFeatureReader.FromReport(AmdGpuReader.Read(FakeAdlx.EntryPoints()), RadeonDesktop());
        Assert.Equal(GpuAvailability.Unreadable, notStarted.Availability);
        Assert.Null(notStarted.Enabled);

        var noDriver = GpuFeatureReader.FromReport(new AmdAdlxReport(AmdAvailability.NoDriver, null, null, [], "DllMissing", null, []), RadeonDesktop());
        Assert.Equal(GpuAvailability.NoDriver, noDriver.Availability);
    }
}
