using Mesura.Core.Facts;
using Mesura.Core.GpuControl;

namespace Mesura.Core.Tests.Windows;

/// <summary>1.0 P6: display and variable-refresh facts for the tests of the variable-refresh set (a model of the PC, never a real reading).</summary>
internal static class SyncFixtures
{
    public const string GamingLuid = "00000000:0000A001";
    public const string OtherLuid = "00000000:0000A002";

    public static GpuAdapterFact Adapter(int vendor, string luid = GamingLuid, bool integrated = false) =>
        new(luid, vendor switch { GpuRoles.NvidiaVendorId => "NVIDIA GeForce RTX 3080", GpuRoles.AmdVendorId => "AMD Radeon RX 9070 XT", _ => "Intel Iris Xe Graphics" },
            vendor, 0x1234, 1, integrated, true, "1.0", 8UL << 30);

    /// <summary>One hardware adapter of <paramref name="vendor"/>, the gaming one.</summary>
    public static GpuRoleAssessment Roles(int vendor)
    {
        var entry = new GpuRoleEntry(Adapter(vendor), GpuRole.Gaming, 1, 1);
        return new GpuRoleAssessment([entry], entry, GpuRoleBasis.SingleHardwareAdapter, "It is this PC's only hardware graphics adapter.", []);
    }

    /// <summary>A hybrid laptop: the integrated GPU drives the panel and the discrete one runs games.</summary>
    public static GpuRoleAssessment Hybrid(int dgpuVendor)
    {
        var dgpu = new GpuRoleEntry(Adapter(dgpuVendor), GpuRole.Gaming, 1, 0);
        var igpu = new GpuRoleEntry(Adapter(GpuRoles.AmdVendorId, OtherLuid, integrated: true), GpuRole.DisplayOnly, 2, 1);
        return new GpuRoleAssessment([dgpu, igpu], dgpu, GpuRoleBasis.WindowsHighPerformanceOrder, "Windows ranks it first for high performance.", []);
    }

    public static GraphicsDisplay Display(uint hz = 144, int highest = 144, string luid = GamingLuid, string output = @"\\.\DISPLAY1") =>
        new(luid, "Monitor", false, new RefreshRate(hz, 1), highest, output);

    public static VrrAssessment Vrr(string vendor, params (string Output, bool? Possible, bool? Enabled)[] displays) =>
        DisplayVrr.Assess(displays.Select((d, i) => new VrrDisplayFact(vendor, i, "Monitor", vendor == "NVIDIA" ? d.Output : null, 144, d.Possible, d.Enabled, null)));

    /// <summary>The set's conditions all met: one display at 144 Hz (its highest) on the gaming GPU of <paramref name="vendor"/>, variable refresh on.</summary>
    public static DisplaySyncFacts Met(int vendor, uint hz = 144) =>
        new(Roles(vendor), [Display(hz, (int)hz)], null, Vrr(vendor == GpuRoles.NvidiaVendorId ? "NVIDIA" : "AMD", (@"\\.\DISPLAY1", true, true)), null);
}
