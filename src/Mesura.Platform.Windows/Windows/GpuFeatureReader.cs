using System.Globalization;
using System.Management;
using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;

namespace Mesura.Platform.Windows.Windows;

/// <summary>
/// Answers the engine's question "what does the GPU driver say about this switch" (0.6: AMD Anti-Lag). ADLX is asked only when Windows lists an AMD display adapter, so an NVIDIA or Intel PC (even one
/// with AMD's software installed) never loads the AMD driver library from here. The reading is the read-only <see cref="AmdGpuReader"/>, run in the command line (<see cref="AmdCommandLine"/>) when the
/// caller is the window, because a crash inside AMD's library cannot be caught by managed code; each reading keeps one ADLX session and unloads the library after it (docs/adlx-integration.md, lifecycle rule).
/// </summary>
internal static class GpuFeatureReader
{
    private const string AmdPciVendor = "VEN_1002";

    /// <remarks>
    /// One setting read on its own: a pass of its own (<see cref="GraphicsReadPass"/>) that reads only what this setting needs. The window never calls a driver's library in its own process
    /// (an access violation there ends the process): it asks the command line; the command line calls the libraries directly.
    /// </remarks>
    public static GpuFeatureReading? Read(string vendor, string feature, ISystemSettingSource? source = null, Func<bool?>? adapterPresent = null)
    {
        var sources = GraphicsReadSources.For(source);
        return new GraphicsReadPass(adapterPresent is null ? sources : sources with { AmdAdapterPresent = adapterPresent }).ReadGpuFeature(vendor, feature);
    }

    /// <summary>
    /// The reading for Anti-Lag from an ADLX report and the PC's GPU roles (separate so the choice of GPU is testable). 1.0 P1 (G-01): the GPU is chosen by identity, not by its place in ADLX's
    /// list. When Windows' gaming adapter is a Radeon, the ADLX GPU with its PCI identity is read and the reading is for the gaming GPU. When games run on an adapter of another maker, or the gaming
    /// adapter is unknown or can't be matched to exactly one ADLX GPU, the reading says so (<see cref="GpuTarget"/>), and the engine leaves the operation out; the GPU then read is the one 0.6 read
    /// (discrete with Anti-Lag, then any with Anti-Lag, then the first), so a change made before 1.0 is still checked and undone on the GPU it was made on.
    /// </summary>
    internal static GpuFeatureReading FromReport(AmdAdlxReport report, GpuRoleAssessment roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        switch (report.Availability)
        {
            case AmdAvailability.NoDriver:
                return GpuFeatureReading.None(GpuAvailability.NoDriver, report.Failure);
            case AmdAvailability.Unusable or AmdAvailability.NotStarted:
                return GpuFeatureReading.None(GpuAvailability.Unreadable, report.Failure ?? "ADLX did not start.");
        }

        if (report.Gpus.Count == 0)
        {
            return GpuFeatureReading.None(GpuAvailability.Unreadable, "ADLX lists no GPU.");
        }

        // 0.6's choice: a discrete card that offers Anti-Lag first, then any GPU that does; otherwise the first GPU, so the answer says why it isn't offered.
        var fallback = report.Gpus.FirstOrDefault(g => g.AntiLag.Supported == true && g.External == true)
            ?? report.Gpus.FirstOrDefault(g => g.AntiLag.Supported == true)
            ?? report.Gpus[0];

        GpuFeatureReading Of(AmdGpuReport gpu, GpuTarget target, string? note) =>
            new(GpuAvailability.Available, gpu.Name, gpu.Index, gpu.AntiLag.Supported, gpu.AntiLag.Enabled, gpu.AntiLagLevel, gpu.AntiLag.Problem, target, note);

        if (roles.Gaming is not { } gaming)
        {
            return Of(fallback, GpuTarget.Unknown, roles.Explanation);
        }

        var gamingName = gaming.Adapter.Name ?? gaming.Adapter.PciIdentity ?? "another graphics adapter";
        if (gaming.Adapter.VendorId != GpuRoles.AmdVendorId)
        {
            return Of(fallback, gaming.Adapter.VendorId is null ? GpuTarget.Unknown : GpuTarget.NotGaming, gaming.Adapter.VendorId is null
                ? $"Windows didn't give the PCI vendor of {gamingName}, the adapter games run on."
                : $"Games here run on {gamingName}.");
        }

        // Exactly one ADLX GPU with the gaming adapter's PCI identity (AmdGpuIdentity): none or several is "unknown", never the first one listed.
        var matches = report.Gpus.Where(g => AmdGpuIdentity.Matches(g, gaming.Adapter)).ToList();
        if (matches.Count == 1)
        {
            // 1.0 F0 (F0-01): the driver version is Windows' for this very adapter (matched by PCI identity), so drift compares like with like; it is never given for a fallback GPU.
            return Of(matches[0], GpuTarget.Gaming, null) with { DriverVersion = gaming.Adapter.DriverVersion, GpuIdentity = gaming.Adapter.PciIdentity };
        }

        var unreadable = report.Gpus.Count(g => AmdGpuIdentity.Of(g, out _) is null);
        return Of(fallback, GpuTarget.Unknown, matches.Count == 0
            ? $"Games here run on {gamingName}, which the AMD driver's list of GPUs doesn't show by its PCI identity ({gaming.Adapter.PciIdentity ?? "unread"})."
                + (unreadable > 0 ? $" The driver gave no usable identity for {unreadable} of its {report.Gpus.Count} GPU(s)." : string.Empty)
            : $"Games here run on {gamingName}, and the AMD driver lists {matches.Count} GPUs with its PCI identity, so Mesura can't tell which one it is.");
    }

    /// <summary>
    /// 1.0 P6: the reading of an AMD setting other than Anti-Lag (the frame rate target, SAM, FreeSync) for the GPU games run on, chosen by identity exactly as Anti-Lag's (<see cref="FromReport(AmdAdlxReport, GpuRoleAssessment)"/>),
    /// with the state in the words of <see cref="GpuSetting.DesiredState"/>. FreeSync is the setting of the one display that GPU drives (by ADLX's unique id); none or several is unknown.
    /// </summary>
    internal static GpuFeatureReading FromReport(AmdAdlxReport report, GpuRoleAssessment roles, string feature)
    {
        var chosen = FromReport(report, roles);
        if (chosen.Availability != GpuAvailability.Available || report.Gpus.FirstOrDefault(g => g.Index == chosen.GpuIndex) is not { } gpu)
        {
            return chosen;
        }

        switch (feature.ToLowerInvariant())
        {
            case GpuSetting.FrameRateTarget:
                return chosen with
                {
                    Supported = gpu.FrameRateTarget.Supported,
                    Enabled = gpu.FrameRateTarget.Enabled,
                    Level = null,
                    Note = gpu.FrameRateTarget.Problem,
                    State = gpu.FrameRateTarget.Enabled switch
                    {
                        true when gpu.FrameRateTargetFps is { } fps => string.Create(CultureInfo.InvariantCulture, $"on:{fps}"),
                        false => "off",
                        _ => null,
                    },
                };
            case GpuSetting.SmartAccessMemory:
                return chosen with
                {
                    Supported = gpu.SmartAccessMemory.Supported,
                    Enabled = gpu.SmartAccessMemory.Enabled,
                    Level = null,
                    Note = gpu.SmartAccessMemory.Problem,
                    State = gpu.SmartAccessMemory.Enabled is { } sam ? (sam ? "on" : "off") : null,
                };
            default:
                var displays = report.Displays.Where(d => d.Index >= 0 && gpu.UniqueId is { } id && d.GpuUniqueId == id).ToList();
                if (displays.Count != 1)
                {
                    return chosen with
                    {
                        Supported = null, Enabled = null, Level = null, State = null,
                        Note = $"The AMD driver lists {displays.Count} display(s) on {gpu.Name ?? "this GPU"}; FreeSync is set only for exactly one.",
                    };
                }

                var display = displays[0];
                return chosen with
                {
                    Supported = display.FreeSync.Supported,
                    Enabled = display.FreeSync.Enabled,
                    Level = null,
                    Note = display.FreeSync.Problem,
                    State = display.FreeSync.Enabled is { } on ? (on ? "on" : "off") : null,
                    DisplayIndex = display.Index,
                };
        }
    }

    /// <summary>
    /// 1.0 P6: the reading of one NVIDIA Base Profile setting (<see cref="DrsSettings"/>) from NVIDIA's report, for the GPU games run on. The Base Profile is the driver's own, not a GPU's, so
    /// the gaming GPU only has to be an NVIDIA one; a current global profile other than the Base Profile is a reason of its own (R-N5: a Base Profile value would not apply). The state is
    /// <c>absent</c>, <c>user:v</c>, <c>predefined:v</c> or <c>inherited:v</c>, as the writer classifies it (<see cref="DrsRules.Classify"/>).
    /// </summary>
    internal static GpuFeatureReading FromNvidia(NvidiaReport report, GpuRoleAssessment roles, string feature)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(roles);
        if (DrsSettings.ByKey(feature) is not { } setting)
        {
            return GpuFeatureReading.None(GpuAvailability.Unreadable, $"'{feature}' is not an NVIDIA setting Mesura reads.");
        }

        if (!roles.Adapters.Any(a => a.Adapter.VendorId == GpuRoles.NvidiaVendorId))
        {
            return roles.Adapters.Count == 0
                ? GpuFeatureReading.None(GpuAvailability.Unreadable, roles.Explanation)
                : GpuFeatureReading.None(GpuAvailability.NoAdapter);
        }

        switch (report.Availability)
        {
            case NvidiaAvailability.NoDriver:
                return GpuFeatureReading.None(GpuAvailability.NoDriver, report.Failure);
            case NvidiaAvailability.Unusable or NvidiaAvailability.NotStarted:
                return GpuFeatureReading.None(GpuAvailability.Unreadable, report.Failure ?? "NVAPI did not start.");
        }

        var (target, note) = roles.Gaming is not { } gaming ? (GpuTarget.Unknown, roles.Explanation)
            : gaming.Adapter.VendorId == GpuRoles.NvidiaVendorId ? (GpuTarget.Gaming, (string?)null)
            : gaming.Adapter.VendorId is null ? (GpuTarget.Unknown, "Windows didn't give the PCI vendor of the adapter games run on.")
            : (GpuTarget.NotGaming, $"Games here run on {gaming.Adapter.Name ?? gaming.Adapter.PciIdentity ?? "another adapter"}.");
        var name = roles.Gaming?.Adapter.VendorId == GpuRoles.NvidiaVendorId ? roles.Gaming.Adapter.Name : report.Gpus.FirstOrDefault()?.Name;
        // 1.0 F0 (F0-01): the Base Profile is the driver's, so the version is Windows' for the NVIDIA adapter games run on; when games run elsewhere or that is unknown, none is given.
        var gamingNvidia = target == GpuTarget.Gaming ? roles.Gaming!.Adapter : null;
        GpuFeatureReading Of(bool? supported, string? state, string? why, string? code = null) =>
            new(GpuAvailability.Available, name, 0, supported, null, null, why, target, note, state, null, code, gamingNvidia?.DriverVersion, gamingNvidia?.PciIdentity);

        var baseProfile = report.Profiles.FirstOrDefault(p => p.Kind == "base");
        if (baseProfile is null || baseProfile.Problem is not null)
        {
            return Of(null, null, $"The Base Profile could not be read ({baseProfile?.Problem ?? "no answer"}).");
        }

        var global = report.Profiles.FirstOrDefault(p => p.Kind == "currentGlobal");
        if (global?.SameAsBase is not true)
        {
            return global?.SameAsBase is false
                ? Of(true, null, "NVIDIA's current global profile is not the Base Profile (another global profile was chosen in NVIDIA Control Panel), so a Base Profile value would not apply.",
                    Mesura.Core.Profiles.PlanReason.NvidiaGlobalNotBase)
                : Of(null, null, "NVIDIA's current global profile could not be read.");
        }

        var reading = baseProfile.Settings.FirstOrDefault(s => s.Id.Equals(string.Create(CultureInfo.InvariantCulture, $"0x{setting.Id:X8}"), StringComparison.OrdinalIgnoreCase));
        return reading switch
        {
            null or { Set: null } => Of(null, null, $"{setting.Label} could not be read ({reading?.Status ?? "not in the report"})."),
            { Set: false } => Of(true, "absent", null),
            { Value: null } => Of(null, null, $"{setting.Label} is not a DWORD setting."),
            { Value: { } value, Source: { } source } => Of(true, source.StartsWith("global", StringComparison.Ordinal) || source.StartsWith("driver default", StringComparison.Ordinal)
                ? string.Create(CultureInfo.InvariantCulture, $"inherited:{value}")
                : source.EndsWith("(predefined)", StringComparison.Ordinal)
                    ? string.Create(CultureInfo.InvariantCulture, $"predefined:{value}")
                    : string.Create(CultureInfo.InvariantCulture, $"user:{value}"), null),
            _ => Of(null, null, $"{setting.Label} could not be classified."),
        };
    }

    internal static bool? AmdAdapterPresent()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT PNPDeviceID FROM Win32_VideoController");
            using var results = searcher.Get();
            var any = false;
            foreach (var row in results)
            {
                using (row)
                {
                    any |= (row["PNPDeviceID"] as string)?.Contains(AmdPciVendor, StringComparison.OrdinalIgnoreCase) == true;
                }
            }

            return any;
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
