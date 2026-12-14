using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>
/// The string key of an Activity title for a Windows apply or undo, and its count (<c>null</c>: a title without a count). With a count the window words it as a plural and names
/// the one step when there is exactly one.
/// </summary>
public sealed record RunTitle(string Key, int? Count)
{
    /// <summary>Every key <see cref="For"/> can return (the localization tables must hold each, with its plural forms where it has a count).</summary>
    public static readonly IReadOnlyList<RunTitle> All =
    [
        new("Activity.WindowsTried", 0), new("Activity.WindowsApplied", 0), new("Activity.WindowsReverted", 0),
        new("Activity.GpuApplied", 0), new("Activity.GpuReverted", 0), new("Activity.MixedApplied", null), new("Activity.MixedReverted", null),
        new("Activity.InterruptedGpu", 0), new("Activity.InterruptedGpuUndo", 0), new("Activity.InterruptedMixed", null), new("Activity.InterruptedMixedUndo", null),
    ];

    /// <summary>
    /// 1.0 F3 (F3-05 corrective): the title of a <c>windows-apply</c> or <c>windows-revert</c> record, by what it actually kept (<see cref="RunContent"/>, the kinds of the recorded
    /// changes; never a mark or the run's status): Windows settings only keep their titles from before; graphics driver settings only (AMD or NVIDIA) are named as such; both are
    /// named together. An interrupted record says it is unfinished. <c>null</c> for any other operation (the window keeps its own titles for those).
    /// </summary>
    public static RunTitle? For(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Operation is not ("windows-apply" or "windows-revert"))
        {
            return null;
        }

        var undo = run.Operation == "windows-revert";
        var kept = RunContent.Of(run);
        if (run.WasInterrupted && kept.Kind != RunContentKind.Windows)
        {
            var suffix = undo ? "Undo" : "";
            return kept.Kind == RunContentKind.Gpu ? new($"Activity.InterruptedGpu{suffix}", kept.GpuSteps) : new($"Activity.InterruptedMixed{suffix}", null);
        }

        if (undo)
        {
            return kept.Kind switch
            {
                RunContentKind.Gpu => new("Activity.GpuReverted", kept.GpuSteps),
                RunContentKind.Mixed => new("Activity.MixedReverted", null),
                _ => new("Activity.WindowsReverted", run.WindowsSteps.Count(s => s.Status == WindowsOpStatus.Reverted)),
            };
        }

        var applied = run.WindowsSteps.Count(s => s.Status == WindowsOpStatus.Applied);
        return applied == 0 ? new("Activity.WindowsTried", run.WindowsSteps.Count)
            : kept.Kind switch
            {
                RunContentKind.Gpu => new("Activity.GpuApplied", kept.GpuSteps),
                RunContentKind.Mixed => new("Activity.MixedApplied", null),
                _ => new("Activity.WindowsApplied", applied),
            };
    }
}
