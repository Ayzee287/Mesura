using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Windows;

namespace Mesura.Platform.Tests.Gpu;

/// <summary>
/// 1.0 F0 (F0-01): a reading carries a driver version only for the adapter it is about, matched by PCI identity: the gaming Radeon the AMD driver lists by that identity, or the NVIDIA adapter
/// games run on. When games run on another adapter, or the gaming adapter isn't known or can't be matched, no version is given: a version is never taken from another GPU. Models only.
/// </summary>
[Collection("fake-adlx")]
public sealed class DriverEvidenceReadingTests
{
    private static GpuAdapterFact Adapter(string luid, string name, int vendor, int device, bool integrated, string driver) =>
        new(luid, name, vendor, device, 0xC0, integrated, true, driver, integrated ? 512UL << 20 : 16UL << 30);

    private static GpuFeatureReading Amd(GpuRoleAssessment roles, string feature = GpuSetting.SmartAccessMemory)
    {
        FakeAdlx.Reset(new FakeGpu());
        return GpuFeatureReader.FromReport(AmdGpuReader.Read(FakeAdlx.EntryPoints()), roles, feature);
    }

    [Fact]
    public void The_gaming_radeon_matched_by_identity_gives_its_own_driver_version()
    {
        var roles = GpuRoles.Assess([Adapter("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, false, "32.0.21025.1001")], null, ["A"]);

        var reading = Amd(roles);

        Assert.Equal(GpuTarget.Gaming, reading.Target);
        Assert.Equal("32.0.21025.1001", reading.DriverVersion);
        Assert.Equal("1002:7550 rev C0", reading.GpuIdentity);
        Assert.Equal(reading.DriverVersion, Amd(roles, GpuSetting.AntiLag).DriverVersion);
    }

    [Fact]
    public void No_version_when_games_run_on_another_adapter_or_the_radeon_cant_be_matched()
    {
        // Games run on an NVIDIA card; the Radeon beside it is read (0.6's choice) but its driver isn't the gaming adapter's: no version is attributed.
        var other = GpuRoles.Assess(
            [Adapter("I", "AMD Radeon(TM) Graphics", 0x1002, 0x1636, true, "31.0.12002.1"), Adapter("N", "NVIDIA GeForce RTX 3060 Laptop GPU", GpuRoles.NvidiaVendorId, 0x2560, false, "32.0.15.6636")],
            ["N", "I"], ["I"]);
        var notGaming = Amd(other);
        Assert.Equal(GpuTarget.NotGaming, notGaming.Target);
        Assert.Null(notGaming.DriverVersion);
        Assert.Null(notGaming.GpuIdentity);

        // The gaming adapter is a Radeon of another device id than the one ADLX lists: unmatched, so unknown, and no version.
        var unmatched = Amd(GpuRoles.Assess([Adapter("A", "AMD Radeon RX 7900 XTX", 0x1002, 0x744C, false, "32.0.21025.1001")], null, ["A"]));
        Assert.Equal(GpuTarget.Unknown, unmatched.Target);
        Assert.Null(unmatched.DriverVersion);
    }

    private static NvidiaReport Report() =>
        new(NvidiaAvailability.Available, "591.00", "r590", [new NvidiaGpuReport(0, "NVIDIA GeForce RTX 3080", [])],
            [
                new NvidiaProfileReport("base", null, [new NvidiaSettingReading("0x1057EB71", "Power management mode", false, null, null, "OK")], null),
                new NvidiaProfileReport("currentGlobal", true, [], null),
            ], null);

    [Fact]
    public void An_nvidia_reading_gives_the_gaming_nvidia_adapters_version_and_none_when_games_run_elsewhere()
    {
        var nvidia = GpuRoles.Assess([Adapter("N", "NVIDIA GeForce RTX 3080", GpuRoles.NvidiaVendorId, 0x2206, false, "32.0.15.6636")], null, ["N"]);
        var gaming = GpuFeatureReader.FromNvidia(Report(), nvidia, "power-mode");
        Assert.Equal(("32.0.15.6636", "10DE:2206 rev C0"), (gaming.DriverVersion, gaming.GpuIdentity));
        Assert.Equal("absent", gaming.State);

        var amdGaming = GpuRoles.Assess(
            [Adapter("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, false, "32.0.21025.1001"), Adapter("N", "NVIDIA GeForce RTX 3080", GpuRoles.NvidiaVendorId, 0x2206, false, "32.0.15.6636")],
            ["A", "N"], ["A"]);
        var elsewhere = GpuFeatureReader.FromNvidia(Report(), amdGaming, "power-mode");
        Assert.Equal(GpuTarget.NotGaming, elsewhere.Target);
        Assert.Null(elsewhere.DriverVersion); // never the Radeon's version, and the NVIDIA adapter isn't the one games use
        Assert.Null(elsewhere.GpuIdentity);
    }
}
