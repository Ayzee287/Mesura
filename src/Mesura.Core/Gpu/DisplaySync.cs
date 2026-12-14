using Mesura.Core.Checks;

namespace Mesura.Core.GpuControl;

/// <summary>
/// What the variable-refresh set's conditions are judged on (1.0 P6, policy 11 §3): the GPU roles and Windows' active displays (read without any vendor library) and what the drivers say about variable
/// refresh on each display (read by the command line). Each part that couldn't be read is <c>null</c> with the reason, never a guess.
/// </summary>
public sealed record DisplaySyncFacts(GpuRoleAssessment Roles, IReadOnlyList<GraphicsDisplay>? Displays, string? DisplaysProblem, VrrAssessment? Vrr, string? VrrProblem);

/// <summary>
/// The conditions of policy 11 §3 for this PC now: each <c>true</c>, <c>false</c>, or <c>null</c> when a fact it depends on wasn't read (the engine then writes nothing). <see cref="RefreshHz"/> is the
/// exact refresh rate of the one active display, from which the cap is worked out.
/// </summary>
/// <param name="Single">Exactly one active display.</param>
/// <param name="OnGamingGpu">That display is driven by the GPU games run on.</param>
/// <param name="VrrActive">The gaming GPU's driver says variable refresh is on for that display (G-SYNC, G-SYNC Compatible or FreeSync), and only one of its reports is about it.</param>
/// <param name="AtHighestRefresh">The display runs at the highest refresh rate Windows offers at its resolution.</param>
/// <param name="AnyVrrActive">Some display has variable refresh on (the Windows switch's own condition, policy 11 §3: it needs no single display).</param>
public sealed record DisplaySyncVerdict(bool? Single, bool? OnGamingGpu, bool? VrrActive, bool? AtHighestRefresh, bool? AnyVrrActive, double? RefreshHz)
{
    /// <summary>The frame limit for this display (<see cref="DisplaySync.Cap"/>), or <c>null</c> when the refresh rate is unknown or out of range.</summary>
    public int? Cap => RefreshHz is { } hz ? DisplaySync.Cap(hz) : null;

    /// <summary>Whether every condition of the set holds (single, on the gaming GPU, VRR on, highest refresh) and a cap could be worked out.</summary>
    public bool SetHolds => Single == true && OnGamingGpu == true && VrrActive == true && AtHighestRefresh == true && Cap is not null;
}

/// <summary>
/// The variable-refresh set's rules (policy 11): the cap formula and the conditions, pure. Mesura never chooses a way to sync for the user; it fits the driver to variable refresh the user already turned
/// on, only with exactly one active display, on the gaming GPU, at its highest refresh rate.
/// </summary>
public static class DisplaySync
{
    /// <summary>
    /// The frame limit for refresh rate <paramref name="refreshHz"/>: <c>floor(r − r²/3600)</c> (policy 11 §2: 59 at 60 Hz, 116 at 120, 138 at 144, 224 at 240). <c>null</c> outside 30–1000 Hz, which
    /// no display Mesura plans for reports.
    /// </summary>
    public static int? Cap(double refreshHz) =>
        double.IsFinite(refreshHz) && refreshHz is >= 30 and <= 1000 ? (int)Math.Floor(refreshHz - (refreshHz * refreshHz / 3600)) : null;

    public static DisplaySyncVerdict Assess(DisplaySyncFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        bool? single = facts.Displays is null ? null : facts.Displays.Count == 1;
        var display = single == true ? facts.Displays![0] : null;

        // Every per-display condition is false with several displays (the set doesn't apply) and unknown when the displays weren't read.
        bool? NoDisplay() => single == false ? false : null;

        bool? onGaming = display is null ? NoDisplay()
            : facts.Roles.Gaming is not { } gaming ? null
            : string.Equals(gaming.Adapter.Luid, display.AdapterLuid, StringComparison.OrdinalIgnoreCase);

        double? hz = display?.Refresh is { } rate ? (double)rate.Numerator / rate.Denominator : null;
        bool? atHighest = display is null ? NoDisplay()
            : display.Refresh is { } refresh && display.HighestOfferedHz is { } highest and > 0 ? !RefreshBelowMaxCheck.IsBelow(refresh, highest) : null;

        return new DisplaySyncVerdict(single, onGaming, display is null ? NoDisplay() : VrrOf(display, facts), atHighest, AnyActive(facts.Vrr), hz);
    }

    /// <summary>
    /// Variable refresh on the one display, by the gaming GPU's own driver: NVIDIA's report is tied to the display by Windows' output name; AMD's list must hold exactly one display. Another maker's GPU
    /// has no writer for the set (false); anything ambiguous or unanswered is unknown.
    /// </summary>
    private static bool? VrrOf(GraphicsDisplay display, DisplaySyncFacts facts)
    {
        if (facts.Roles.Gaming is not { } gaming || facts.Vrr is not { } vrr)
        {
            return null;
        }

        List<VrrDisplayVerdict> candidates;
        switch (gaming.Adapter.VendorId)
        {
            case GpuRoles.NvidiaVendorId:
                if (display.Output is null)
                {
                    return null;
                }

                candidates = [.. vrr.Displays.Where(v => v.Fact.Vendor == "NVIDIA" && string.Equals(v.Fact.Output, display.Output, StringComparison.OrdinalIgnoreCase))];
                break;
            case GpuRoles.AmdVendorId:
                candidates = [.. vrr.Displays.Where(v => v.Fact.Vendor == "AMD")];
                break;
            case null:
                return null;
            default:
                return false;
        }

        if (candidates.Count != 1)
        {
            return null;
        }

        return IsOn(candidates[0].Fact);
    }

    /// <summary>
    /// Whether the driver says variable refresh is on for a display, from its own answers (not the page's verdict, which calls "possible, state unread" something that can be turned on): on only
    /// when it says on; off when it says not possible or off; unknown when it didn't say.
    /// </summary>
    private static bool? IsOn(VrrDisplayFact fact) =>
        fact.Enabled == true ? true
        : fact.Possible == false ? false
        : fact.Possible is null || fact.Enabled is null ? null
        : false;

    private static bool? AnyActive(VrrAssessment? vrr) =>
        vrr is null ? null
        : vrr.Displays.Any(v => IsOn(v.Fact) == true) ? true
        : vrr.Displays.Any(v => IsOn(v.Fact) is null) ? null
        : false;
}
