using Mesura.Core.Windows;

namespace Mesura.Core.GpuControl;

/// <summary>
/// What a Graphics setting is for, the groups of the Graphics page (1.0 F7-01, research 07 H.1 #3). Image quality and frame generation are not a group: they are excluded from 1.0 entirely (OD-4),
/// and Auto HDR is shown only as a fact.
/// </summary>
public enum GraphicsFunction
{
    /// <summary>Latency and frame pacing: Anti-Lag, NVIDIA Low Latency.</summary>
    LatencyAndFrames,

    /// <summary>Synchronisation and variable refresh: the frame limit and V-Sync for variable refresh, FreeSync, Windows' variable refresh rate.</summary>
    SyncAndVrr,

    /// <summary>Performance and power: NVIDIA's power mode, SmartAccess Memory, hardware-accelerated GPU scheduling.</summary>
    PerformanceAndPower,

    /// <summary>The driver's shader cache.</summary>
    CacheAndDriver,

    /// <summary>Windows' own graphics settings.</summary>
    Windows,
}

/// <summary>
/// The function each Graphics catalog operation serves, and the notes the page and the confirmation give with it. Every operation of the Graphics category in the full catalog (held-back ones
/// included) has exactly one function; a test keeps that true, so a new Graphics operation can't reach the page without a group.
/// </summary>
public static class GraphicsFunctions
{
    /// <summary>The catalog category of graphics operations.</summary>
    public const string Category = "Graphics";

    private static readonly Dictionary<string, GraphicsFunction> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gpu.amd-anti-lag-on"] = GraphicsFunction.LatencyAndFrames,
        ["gpu.nvidia-low-latency-on"] = GraphicsFunction.LatencyAndFrames,
        ["gpu.nvidia-vrr-set"] = GraphicsFunction.SyncAndVrr,
        ["gpu.amd-frtc-vrr-cap"] = GraphicsFunction.SyncAndVrr,
        ["gpu.amd-freesync-on"] = GraphicsFunction.SyncAndVrr,
        ["display.windows-vrr-on"] = GraphicsFunction.SyncAndVrr,
        ["gpu.nvidia-power-max"] = GraphicsFunction.PerformanceAndPower,
        ["gpu.amd-sam-on"] = GraphicsFunction.PerformanceAndPower,
        ["gpu.hardware-scheduling-on"] = GraphicsFunction.PerformanceAndPower,
        ["gpu.nvidia-shader-cache-unlimited"] = GraphicsFunction.CacheAndDriver,
        ["display.windowed-optimizations-on"] = GraphicsFunction.Windows,
        ["display.graphics-defaults"] = GraphicsFunction.Windows,
    };

    /// <summary>
    /// The operations that carry OD-6's warning wherever they are offered: NVIDIA's maximum-performance power mode and Low Latency keep the GPU's clocks up, which costs power and heat and drains a
    /// laptop's battery faster.
    /// </summary>
    private static readonly HashSet<string> PowerNotice = new(StringComparer.OrdinalIgnoreCase) { "gpu.nvidia-power-max", "gpu.nvidia-low-latency-on" };

    /// <summary>
    /// Operations of the catalog's Graphics category that are not on the Graphics page: Xbox Game Bar's recording policy and its controller button are Game Bar settings, not settings of a graphics
    /// driver or of Windows' display; Optimize and All settings offer them. Listed by id, so a new Graphics operation must be placed one way or the other (a test keeps that true).
    /// </summary>
    public static IReadOnlyCollection<string> NotOnPage { get; } = ["gaming.game-recording-policy-off", "gaming.controller-game-bar-off"];

    /// <summary>Every operation that has a function, in no particular order.</summary>
    public static IReadOnlyCollection<string> Ids => Map.Keys;

    /// <summary>The function of a Graphics operation, or null when the id is not a Graphics operation.</summary>
    public static GraphicsFunction? Of(string id) => Map.TryGetValue(id, out var f) ? f : null;

    /// <summary>Whether the operation carries OD-6's power, heat and battery warning.</summary>
    public static bool HasPowerNotice(string id) => PowerNotice.Contains(id);

    /// <summary>
    /// The Graphics operations a page may offer for a change from this catalog: those of the Graphics category with a function, that change something (an observation is not offered) and that are not
    /// held back in this build (<paramref name="heldBack"/>: <see cref="WindowsCatalog.IsHeldBack"/> in the product). The catalog itself already leaves held-back operations out; this is the second,
    /// independent check, so a held-back operation never gets an Apply on the page whatever catalog is loaded.
    /// </summary>
    public static IReadOnlyList<WindowsOperation> Offered(WindowsCatalog catalog, Func<string, bool> heldBack)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(heldBack);
        return [.. catalog.Operations.Where(o => string.Equals(o.Category, Category, StringComparison.OrdinalIgnoreCase) && Of(o.Id) is not null && o.Observation is null && !heldBack(o.Id))];
    }
}
