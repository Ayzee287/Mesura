using Mesura.Core.GpuControl;

namespace Mesura.Setup.Windows.Gpu;

/// <summary>
/// The read-only Graphics page's way to what the GPU drivers say (1.0 P1). It only reads, through Mesura's own command line (<see cref="GpuCommandLineRunner"/>), so the window never loads a vendor's
/// library; it offers no write of any kind.
/// </summary>
public static class GraphicsReadings
{
    /// <summary>Variable refresh on each display as the drivers report it, or <c>null</c> with the reason in <paramref name="notes"/>.</summary>
    public static VrrAssessment? ReadVrr(out IReadOnlyList<string> notes) => GpuCommandLineRunner.ReadVrr(out notes);

    /// <summary>What NVIDIA's driver reports, including the Base Profile's settings (1.0 P3, read only), or <c>null</c> when it couldn't be read.</summary>
    public static Mesura.Platform.Windows.Gpu.NvidiaReport? ReadNvidia() => GpuCommandLineRunner.ReadNvidia();

    /// <summary>What AMD's driver reports, including Anti-Lag, the frame rate target and SmartAccess Memory (1.0 P4, read only), or <c>null</c> when it couldn't be read.</summary>
    public static Mesura.Platform.Windows.Gpu.AmdAdlxReport? ReadAmd() => GpuCommandLineRunner.ReadAmd();

    /// <summary>The NVIDIA driver profile applied to one game and its per-game settings (1.0 F7-02, read only), or <c>null</c> when it couldn't be read.</summary>
    public static NvidiaGameReading? ReadNvidiaGame(string exePath) => GpuCommandLineRunner.ReadNvidiaGame(exePath);
}
