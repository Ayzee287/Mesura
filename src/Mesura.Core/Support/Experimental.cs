namespace Mesura.Core.Support;

/// <summary>
/// Work that is built and tested but not part of the released product (0.5.5: the automated NVIDIA driver step and the network adapter tuning collection, both held for the next update). It is
/// off for everyone; a developer switches a feature on with <c>MESURA_EXPERIMENTAL=nvidia-driver-automation,network-adapter-tuning,windows-graphics-tokens</c> (or <c>all</c>), in a Debug or
/// validation build only (<see cref="SwitchesReadable"/>). Nothing in the app offers the switch.
/// </summary>
public static class Experimental
{
    public const string NvidiaDriverAutomation = "nvidia-driver-automation";

    public const string NetworkAdapterTuning = "network-adapter-tuning";

    /// <summary>
    /// 1.0 P5: the Windows graphics token operations (optimizations for windowed games, Windows' variable refresh rate), held back until their write is validated on a real Windows
    /// installation (HW-W1, OD-5). The switch exists for that validation.
    /// </summary>
    public const string WindowsGraphicsTokens = "windows-graphics-tokens";

    /// <summary>1.0 P6: the NVIDIA Base Profile operations of Maximum (OD-6 and the variable-refresh set), held back until HW-N1–N5 and HW-N4 pass on a real NVIDIA card (OD-5).</summary>
    public const string GraphicsNvidia = "graphics-nvidia";

    /// <summary>1.0 P6: the AMD operations of Maximum (the frame rate target in the variable-refresh set, SAM, FreeSync), held back until HW-A2–A5 and HW-A4 pass on a real Radeon (OD-5).</summary>
    /// <remarks>F5-02 (owner decision D1, 2026-12-05): also Anti-Lag (HW-A1, HW-R1, HW-R2) and every command-line AMD write (<c>gpu amd set antilag|sam|freesync|frtc</c>).</remarks>
    public const string GraphicsAmd = "graphics-amd";

    /// <summary>Every switch this version knows, in the order a notice names them.</summary>
    public static IReadOnlyList<string> Known { get; } = [GraphicsNvidia, GraphicsAmd, WindowsGraphicsTokens, NvidiaDriverAutomation, NetworkAdapterTuning];

    /// <summary>
    /// 1.0 F0 (F7-03): the switches that are on in this process, exactly as <see cref="Enabled"/> decides (<c>all</c> turns on every known one). A name this version doesn't know turns
    /// nothing on, so it isn't listed. Empty when none is on.
    /// </summary>
    public static IReadOnlyList<string> Active() => Active(EnvironmentValue());

    /// <summary>The same for a value of the variable (tests; nothing reads the environment here).</summary>
    public static IReadOnlyList<string> Active(string? list) => [.. Known.Where(k => Enabled(k, list))];

    /// <summary>The environment variable that holds the switches.</summary>
    public const string Variable = "MESURA_EXPERIMENTAL";

    /// <summary>
    /// The English notice the command line prints while any switch is on (the window words it in the user's language). It names the switches and claims nothing about them: a switch
    /// only makes held-back work reachable; it doesn't make it validated or safe.
    /// </summary>
    public static string? Notice() => Notice(Active());

    /// <summary>The notice for these switches; <c>null</c> when there are none.</summary>
    public static string? Notice(IReadOnlyList<string> on) => on is { Count: > 0 }
        ? $"Experimental switches on (MESURA_EXPERIMENTAL): {string.Join(", ", on)}. They make work reachable that is held back from the product; being on doesn't make it validated or safe."
        : null;

    public static bool Enabled(string feature) => Enabled(feature, EnvironmentValue());

    /// <summary>
    /// 1.0.0 Stable (owner, 2026-12-14; OD-5): whether this build reads <see cref="Variable"/> at all. Only a Debug build or a validation build made on purpose
    /// (<c>-p:MesuraValidationBuild=true</c>, for the hardware procedures) does; a Release build, which is what the installer ships, never does, so no user can lift a hold-back
    /// by setting the variable. Every switch goes through <see cref="Enabled(string)"/> and <see cref="Active()"/>, so this is the one gate.
    /// </summary>
    public static bool SwitchesReadable =>
#if MESURA_EXPERIMENTAL_SWITCHES
        true;
#else
        false;
#endif

    /// <summary>The variable's value when this build reads it (<see cref="SwitchesReadable"/>); otherwise <c>null</c>, as if it were not set.</summary>
    private static string? EnvironmentValue() => SwitchesReadable ? Environment.GetEnvironmentVariable(Variable) : null;

    /// <summary>Whether <paramref name="feature"/> is on in a value of the variable: named in it, or <c>all</c>.</summary>
    public static bool Enabled(string feature, string? list)
    {
        if (string.IsNullOrWhiteSpace(list))
        {
            return false;
        }

        var named = list.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return named.Contains("all", StringComparer.OrdinalIgnoreCase) || named.Contains(feature, StringComparer.OrdinalIgnoreCase);
    }
}
