using System.Globalization;
using Mesura.Core.Checks;
using Mesura.Core.Facts;
using Mesura.Core.Windows;

namespace Mesura.Core.GpuControl;

/// <summary>One active display output as Windows reports it, for the Graphics page (1.0 P1). Every value Windows did not give is <c>null</c>.</summary>
/// <param name="AdapterLuid">The LUID of the adapter driving it (joins <see cref="GpuAdapterFact.Luid"/> within the same reading).</param>
/// <param name="Internal">Whether it is a built-in panel (eDP, LVDS, internal), or <c>null</c> when the connection was not read.</param>
/// <param name="HighestOfferedHz">The highest progressive refresh Windows offers at the current desktop resolution, in whole Hz as listed.</param>
/// <param name="Output">Windows' source name of the output (<c>\\.\DISPLAY1</c>), which NVIDIA's display report names too (1.0 P6: ties a display to its variable-refresh state).</param>
public sealed record GraphicsDisplay(string AdapterLuid, string? Name, bool? Internal, RefreshRate? Refresh, int? HighestOfferedHz, string? Output = null);

/// <summary>A Windows graphics setting stored as a token in <c>DirectXUserGlobalSettings</c>, as read (the format is not documented by Microsoft, so anything not understood is <see cref="Unrecognized"/>).</summary>
public enum WindowsGraphicsToken
{
    On,
    Off,

    /// <summary>The token is not in the value: Windows' own default applies, which Mesura does not claim to know on this build.</summary>
    NotSet,

    /// <summary>
    /// 1.0 F0 (F4-01): the token is not in the value, and on this exact Windows build its default was observed to be on (<see cref="Mesura.Core.Windows.TokenDefaults"/>): Windows' default,
    /// which is On here. Only for a token with such an observation; any other build reads <see cref="NotSet"/>.
    /// </summary>
    DefaultOn,

    /// <summary>The value or the token is in a form Mesura doesn't understand: shown as such, never interpreted.</summary>
    Unrecognized,

    /// <summary>The value could not be read.</summary>
    Unreadable,
}

/// <summary>Windows' own graphics settings as facts (1.0 P1; Auto HDR is a fact only, OD-4). <see cref="Scheduling"/> is what the graphics kernel reports, not the registry request.</summary>
/// <param name="Scheduling">Hardware-accelerated GPU scheduling in effect: <c>enabled</c>, <c>disabled</c>, <c>unsupported</c>, or <c>null</c> when it couldn't be read.</param>
/// <param name="Raw">1.0 F1 (F1-04): the value as Windows stores it (the token string), for the page's details; <c>null</c> when there is none or it couldn't be read.</param>
public sealed record WindowsGraphicsFacts(string? Scheduling, WindowsGraphicsToken WindowedOptimizations, WindowsGraphicsToken VariableRefreshRate, WindowsGraphicsToken AutoHdr, string? Raw = null);

/// <summary>A finding from the facts alone (research 07-H.1 item 2): a code the window words in its own language, the values it names, and the English sentence for logs and tests.</summary>
public sealed record GraphicsFinding(string Code, IReadOnlyList<string> Values, string English);

/// <summary>Variable refresh as the drivers report it: the assessment, or <c>null</c> when it couldn't be read, with the reasons.</summary>
public sealed record GraphicsVrr(VrrAssessment? Assessment, IReadOnlyList<string> Notes);

/// <summary>What the read-only Graphics page shows (1.0 P1). It holds readings only: nothing in it can change the PC.</summary>
public sealed record GraphicsOverview(GpuRoleAssessment Roles, IReadOnlyList<GraphicsDisplay> Displays, GraphicsVrr Vrr, WindowsGraphicsFacts Windows, IReadOnlyList<GraphicsFinding> Findings)
{
    /// <summary>The adapter driving a display, when it is in the same reading.</summary>
    public GpuRoleEntry? AdapterOf(GraphicsDisplay display) =>
        Roles.Adapters.FirstOrDefault(a => string.Equals(a.Adapter.Luid, display?.AdapterLuid, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Builds the Graphics page's overview from readings (pure). The findings are only what the facts show, never folklore: a display below the highest refresh Windows offers (the same comparison as
/// check 1, <see cref="RefreshBelowMaxCheck.IsBelow"/>), an external display driven by another adapter than the one games run on, a display whose driver says variable refresh is possible and off,
/// and a gaming adapter that couldn't be established.
/// </summary>
public static class GraphicsOverviewBuilder
{
    public const string FindingRefreshBelowMax = "refresh-below-max";
    public const string FindingDisplayNotOnGamingGpu = "display-not-on-gaming-gpu";
    public const string FindingVrrCanEnable = "vrr-can-enable";
    public const string FindingGamingGpuUnknown = "gaming-gpu-unknown";

    /// <summary>
    /// 1.0 F1 (F1-03; R15 as a finding only): NVIDIA's Base Profile forces V-Sync off for every game, whatever set it (a profile import such as <c>mesura-gaming</c>, NVIDIA Control Panel,
    /// another tool). It conflicts with policy 11 (with variable refresh, V-Sync on in the driver beside a limit below the refresh rate). Mesura changes nothing about it here.
    /// </summary>
    public const string FindingNvidiaVsyncForcedOff = "nvidia-vsync-forced-off";

    /// <summary>The finding codes, for the window's string tables.</summary>
    public static IReadOnlyList<string> FindingCodes { get; } = [FindingRefreshBelowMax, FindingDisplayNotOnGamingGpu, FindingVrrCanEnable, FindingGamingGpuUnknown, FindingNvidiaVsyncForcedOff];

    /// <summary>The value names of <c>DirectXUserGlobalSettings</c> (HKCU\Software\Microsoft\DirectX\UserGpuPreferences) read as facts.</summary>
    public const string DirectXSettingsPath = RegistryTokenSetting.DirectXPath;

    public const string DirectXSettingsValue = RegistryTokenSetting.DirectXValue;

    /// <param name="build">The Windows build, and <paramref name="revision"/> its update revision (UBR), for what a missing token means here (<see cref="Mesura.Core.Windows.TokenDefaults"/>); without them a missing token is <see cref="WindowsGraphicsToken.NotSet"/>.</param>
    /// <param name="nvidiaBaseVsync">
    /// 1.0 F1 (F1-03): the V-Sync value NVIDIA's Base Profile holds now (any source: set there, predefined, or from the global profile), or <c>null</c> when it isn't set or wasn't read.
    /// </param>
    public static GraphicsOverview Build(GpuRoleAssessment roles, IReadOnlyList<GraphicsDisplay>? displays, GraphicsVrr vrr, string? scheduling, RegistryReading? directX, int? build = null, int? revision = null,
        uint? nvidiaBaseVsync = null)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(vrr);
        var shown = displays ?? [];
        var findings = new List<GraphicsFinding>();

        if (roles.Gaming is null && roles.Basis != GpuRoleBasis.NoHardwareAdapter)
        {
            findings.Add(new(FindingGamingGpuUnknown, [roles.Basis.ToString()], roles.Explanation));
        }

        foreach (var display in shown)
        {
            var name = display.Name ?? "Display";
            // External displays only: a built-in panel runs lower on battery or under dynamic refresh on purpose, which the facts here can't tell apart (check 1 lowers its certainty for the same reason).
            if (display.Internal == false && display.Refresh is { } refresh && display.HighestOfferedHz is { } highest && highest > 0 && RefreshBelowMaxCheck.IsBelow(refresh, highest))
            {
                var now = Hz(refresh);
                findings.Add(new(FindingRefreshBelowMax, [name, now, highest.ToString(CultureInfo.InvariantCulture)],
                    $"{name} runs at {now} Hz; Windows offers up to {highest} Hz at this resolution."));
            }

            var driving = roles.Adapters.FirstOrDefault(a => string.Equals(a.Adapter.Luid, display.AdapterLuid, StringComparison.OrdinalIgnoreCase));
            if (display.Internal == false && roles.Gaming is { } gaming && driving is { Adapter.Hardware: true } && !ReferenceEquals(driving, gaming))
            {
                var by = driving.Adapter.Name ?? driving.Adapter.PciIdentity ?? "another adapter";
                var games = gaming.Adapter.Name ?? gaming.Adapter.PciIdentity ?? "the gaming adapter";
                findings.Add(new(FindingDisplayNotOnGamingGpu, [name, by, games], $"{name} is connected to {by}; games here run on {games}."));
            }
        }

        foreach (var verdict in vrr.Assessment?.Displays ?? [])
        {
            if (verdict.State == VrrState.CanEnable)
            {
                findings.Add(new(FindingVrrCanEnable, [verdict.Fact.Name, verdict.Fact.Vendor], $"{verdict.Fact.Vendor} says variable refresh is possible on {verdict.Fact.Name} and it is off."));
            }
        }

        // Exactly FORCEOFF: no other value (application-controlled, on, half refresh, absent or unread) raises it.
        if (nvidiaBaseVsync == DrsSettings.VerticalSync.Named["FORCEOFF"])
        {
            findings.Add(new(FindingNvidiaVsyncForcedOff, [],
                "NVIDIA's Base Profile forces vertical sync off for every game. With G-SYNC or G-SYNC Compatible, NVIDIA's guidance is V-Sync on in the driver with a frame limit below the refresh rate; forced off, frames above the refresh rate tear. Mesura doesn't change it from here."));
        }

        return new GraphicsOverview(roles, shown, vrr, Windows(scheduling, directX, build, revision), findings);
    }

    /// <summary>The three tokens read from the raw value (strictly: a value Mesura doesn't fully understand is <see cref="WindowsGraphicsToken.Unrecognized"/> for every token).</summary>
    public static WindowsGraphicsFacts Windows(string? scheduling, RegistryReading? value, int? build = null, int? revision = null)
    {
        // 1.0 F0 (F4-01): a missing token is Windows' default; it is named only where that default was observed on this exact build.
        WindowsGraphicsToken Missing(string key) => build is { } b
            && Mesura.Core.Windows.TokenDefaults.For(key, b, revision) is { Knowledge: Mesura.Core.Windows.TokenDefaultKnowledge.Known, Value: "1" }
            ? WindowsGraphicsToken.DefaultOn
            : WindowsGraphicsToken.NotSet;

        if (value is null || value.Unreadable)
        {
            return new(scheduling, WindowsGraphicsToken.Unreadable, WindowsGraphicsToken.Unreadable, WindowsGraphicsToken.Unreadable);
        }

        if (!value.ValueExists)
        {
            return new(scheduling, Missing(RegistryTokenSetting.WindowedOptimizations), Missing(RegistryTokenSetting.VariableRefreshRate), Missing(RegistryTokenSetting.AutoHdr));
        }

        var raw = value.Value;

        // The same strict parser the token writer uses (1.0 P5, TokenString): what it refuses to rewrite, the page doesn't interpret either.
        var tokens = value.Kind == RegistryKind.String ? TokenString.TryParse(value.Value, out _) : null;
        WindowsGraphicsToken Of(string key) => tokens is null ? WindowsGraphicsToken.Unrecognized
            : tokens.Get(key) switch
            {
                null => Missing(key),
                "1" => WindowsGraphicsToken.On,
                "0" => WindowsGraphicsToken.Off,
                _ => WindowsGraphicsToken.Unrecognized,
            };

        return new(scheduling, Of(RegistryTokenSetting.WindowedOptimizations), Of(RegistryTokenSetting.VariableRefreshRate), Of(RegistryTokenSetting.AutoHdr), raw);
    }

    /// <summary>One raw display output as the page shows it: the signal's refresh (exact) and the highest progressive refresh Windows offers at the current desktop resolution.</summary>
    public static GraphicsDisplay Display(Raw.DisplayOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var resolution = output.DesktopResolution.Value;
        int? highest = null;
        if (resolution is not null && output.OfferedModes.Value is { } modes)
        {
            var progressive = modes.Where(m => m.Width == resolution.Width && m.Height == resolution.Height && !m.Interlaced && m.RefreshHz > 0).ToList();
            highest = progressive.Count > 0 ? progressive.Max(m => m.RefreshHz) : null;
        }

        var kind = output.Connection.IsKnown ? Policies.KindOf(output.Connection.Value) : (DisplayKind?)null;
        return new GraphicsDisplay(
            output.AdapterId,
            output.MonitorName.Value,
            kind switch { DisplayKind.Internal => true, DisplayKind.External => false, _ => null },
            output.SignalRefresh.Value is { Numerator: > 0, Denominator: > 0 } rate ? new RefreshRate(rate.Numerator, rate.Denominator) : null,
            highest,
            output.SourceName.IsKnown ? output.SourceName.Value : null);
    }

    private static string Hz(RefreshRate rate) => ((double)rate.Numerator / rate.Denominator).ToString("0.##", CultureInfo.InvariantCulture);
}
