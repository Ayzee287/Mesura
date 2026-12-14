using Mesura.Core.GpuControl;
using Mesura.Core.Raw;
using Mesura.Platform.Windows.Collectors;

namespace Mesura.Platform.Windows.Gpu;

/// <summary>
/// Reads what the GPU role rule (<see cref="GpuRoles"/>) needs, read only and without any vendor library: Windows' graphics adapters (DXCore), Windows' high-performance order (DXCore
/// <c>Sort</c>) and which adapter drives each active display (<c>QueryDisplayConfig</c>). Nothing here loads <c>nvapi64.dll</c> or <c>amdadlx64.dll</c>, so the window may call it in its own process.
/// A reading that fails is passed on as "could not be read" with Windows' words; it never becomes a role.
/// </summary>
public static class GpuRoleReader
{
    /// <summary>Tests stand in for the PC (the rule itself is tested in Core with the same inputs).</summary>
    internal static Func<GpuRoleAssessment>? ReadOverride { get; set; }

    public static GpuRoleAssessment Read()
    {
        if (ReadOverride is { } fake)
        {
            return fake();
        }

        var problems = new List<string>();
        IReadOnlyList<GpuAdapterFact>? adapters = null;
        try
        {
            adapters = [.. AdapterCollector.Collect().Adapters.Select(Fact)];
        }
        catch (Exception e) when (e is SourceUnavailableException or System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException or OverflowException)
        {
            problems.Add($"Windows' list of graphics adapters couldn't be read: {e.Message}");
        }

        IReadOnlyList<string>? order = null;
        if (adapters is { Count: > 1 })
        {
            try
            {
                order = AdapterCollector.HighPerformanceOrder(out var problem);
                if (problem is not null)
                {
                    problems.Add($"Windows' high-performance order couldn't be read: {problem}");
                }
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException or OverflowException)
            {
                problems.Add($"Windows' high-performance order couldn't be read: {e.Message}");
            }
        }

        IReadOnlyList<string>? displays = null;
        try
        {
            // Only which adapter drives each active path: the paths alone, not the modes (this reading runs before every Anti-Lag evaluation).
            displays = [.. DisplayConfig.QueryActivePaths().Paths.Select(p => DisplayConfig.FormatAdapterId(p.targetInfo.adapterId))];
        }
        catch (Exception e) when (e is SourceUnavailableException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            problems.Add($"Windows' list of active displays couldn't be read: {e.Message}");
        }

        return GpuRoles.Assess(adapters, order, displays, problems);
    }

    /// <summary>The active displays for the Graphics page (read only, no vendor library), or <c>null</c> with the reason when Windows' display list could not be read.</summary>
    public static IReadOnlyList<GraphicsDisplay>? ReadDisplays(out string? problem)
    {
        problem = null;
        try
        {
            return [.. DisplayCollector.Collect().Outputs.Select(GraphicsOverviewBuilder.Display)];
        }
        catch (Exception e) when (e is SourceUnavailableException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            problem = $"Windows' list of active displays couldn't be read: {e.Message}";
            return null;
        }
    }

    internal static GpuAdapterFact Fact(GraphicsAdapter adapter)
    {
        var pci = adapter.PciIds.Value;
        var id = adapter.HardwareId.Value;
        return new GpuAdapterFact(
            adapter.AdapterId,
            adapter.Description.Value,
            pci?.VendorId ?? id?.VendorId,
            pci?.DeviceId ?? id?.DeviceId,
            pci?.RevisionId ?? id?.RevisionId,
            adapter.IsIntegrated.IsKnown ? adapter.IsIntegrated.Value : null,
            adapter.IsHardware.IsKnown ? adapter.IsHardware.Value : null,
            adapter.DriverVersion.Value,
            adapter.DedicatedMemoryBytes.IsKnown ? adapter.DedicatedMemoryBytes.Value : null);
    }
}
