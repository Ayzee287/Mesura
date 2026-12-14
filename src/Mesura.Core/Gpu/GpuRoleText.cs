using System.Globalization;
using System.Text;
using Mesura.Core.Windows;

namespace Mesura.Core.GpuControl;

/// <summary>
/// One GPU in the AMD driver's own list (ADLX), as <c>mesura gpu roles</c> shows it so the Anti-Lag target can be confirmed on a real PC: the ids exactly as the driver gave them, the PCI identity
/// Mesura read from them (or why it couldn't), and whether that is the adapter games run on.
/// </summary>
public sealed record DriverGpuLine(int Index, string? Name, string RawIds, string? Identity, string? Problem, bool MatchesGaming);

/// <summary>What <c>mesura gpu roles</c> prints (1.0 P1): every graphics adapter with its role, the gaming one and why, and, where asked, which GPU AMD Anti-Lag would be read on. Read only.</summary>
public static class GpuRoleText
{
    /// <param name="antiLag">What the AMD driver reading for Anti-Lag targets, or <c>null</c> when it wasn't asked (no AMD adapter listed).</param>
    /// <param name="amdGpus">The AMD driver's GPUs with their identities, or <c>null</c> when the driver wasn't asked.</param>
    public static string Render(GpuRoleAssessment roles, GpuFeatureReading? antiLag, IReadOnlyList<DriverGpuLine>? amdGpus = null)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var text = new StringBuilder();
        text.AppendLine("GPU roles (read only; nothing was changed).");
        text.AppendLine(CultureInfo.InvariantCulture, $"  {roles.Explanation}");
        text.AppendLine(CultureInfo.InvariantCulture, $"  Basis: {roles.Basis}.");

        var index = 0;
        foreach (var entry in roles.Adapters)
        {
            var a = entry.Adapter;
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"Adapter {index++}: {a.Name ?? "unknown name"}  ({a.PciIdentity ?? "PCI identity unread"})");
            text.AppendLine(CultureInfo.InvariantCulture, $"  Role: {Word(entry.Role)}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  Kind: {Kind(a)}; driver {a.DriverVersion ?? "unknown"}; dedicated memory {(a.DedicatedMemoryBytes is { } bytes ? Megabytes(bytes) : "unknown")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  Windows high-performance rank: {(entry.HighPerformanceRank is { } rank ? rank.ToString(CultureInfo.InvariantCulture) : "not read")}; active displays driven: {(entry.DisplaysDriven is { } driven ? driven.ToString(CultureInfo.InvariantCulture) : "unknown")}");
        }

        if (amdGpus is not null)
        {
            text.AppendLine();
            text.AppendLine(amdGpus.Count == 0 ? "AMD driver (ADLX): no GPU listed, or the driver wasn't available." : "AMD driver (ADLX) GPUs, matched by PCI identity to the adapter games run on:");
            foreach (var g in amdGpus)
            {
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"  ADLX GPU {g.Index}: {g.Name ?? "unknown name"}; ids as given: {g.RawIds}; identity: {g.Identity ?? $"unreadable ({g.Problem})"}; {(g.MatchesGaming ? "matches the gaming adapter" : "not the gaming adapter")}");
            }
        }

        if (antiLag is not null)
        {
            text.AppendLine();
            text.AppendLine(antiLag.Availability == GpuAvailability.Available
                ? string.Create(CultureInfo.InvariantCulture, $"AMD Anti-Lag would be read on: {antiLag.GpuName ?? "unknown"} (ADLX GPU {antiLag.GpuIndex}); target: {Target(antiLag.Target)}{(antiLag.TargetNote is { } note ? $" ({note})" : string.Empty)}.")
                : $"AMD Anti-Lag: the driver wasn't read ({antiLag.Availability}{(antiLag.Note is { } why ? $": {why}" : string.Empty)}).");
        }

        foreach (var problem in roles.Problems)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"(note) {problem}");
        }

        return text.ToString();
    }

    private static string Word(GpuRole role) => role switch
    {
        GpuRole.Gaming => "gaming (games run on it)",
        GpuRole.DisplayOnly => "display only (drives a display, games run elsewhere)",
        GpuRole.Idle => "idle (no display, games run elsewhere)",
        _ => "unknown",
    };

    private static string Target(GpuTarget target) => target switch
    {
        GpuTarget.Gaming => "the gaming GPU",
        GpuTarget.NotGaming => "not the gaming GPU, so Anti-Lag is not for this PC",
        _ => "not established as the gaming GPU, so Anti-Lag is not applied",
    };

    private static string Kind(GpuAdapterFact a) =>
        a.Hardware is false ? "software" : a.Hardware is null ? "unknown" : a.Integrated switch { true => "integrated", false => "discrete", _ => "hardware, integrated or not unknown" };

    private static string Megabytes(ulong bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024 * 1024)} MB");
}
