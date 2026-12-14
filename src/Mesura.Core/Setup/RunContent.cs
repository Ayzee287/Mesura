using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>What the Windows steps of a run record hold, by the kind of the changes they kept.</summary>
public enum RunContentKind
{
    /// <summary>No step holds a graphics driver change (Windows settings only, or nothing kept).</summary>
    Windows,

    /// <summary>Every step that kept a change holds only graphics driver changes (<see cref="ChangeKind.GpuFeature"/>: AMD or NVIDIA).</summary>
    Gpu,

    /// <summary>Both: Windows settings and graphics driver settings.</summary>
    Mixed,
}

/// <summary>
/// 1.0 F3 (F3-05 corrective, title): what an interrupted run's record actually kept, read from the kinds of its recorded changes (never from a mark such as
/// <see cref="RecordedChange.LeftForUndo"/>), so the window's title never calls a graphics driver setting a Windows setting. Pure: it reads the record only.
/// </summary>
public sealed record RunContent(int WindowsSteps, int GpuSteps)
{
    public RunContentKind Kind => GpuSteps == 0 ? RunContentKind.Windows : WindowsSteps == 0 ? RunContentKind.Gpu : RunContentKind.Mixed;

    /// <summary>
    /// Counts the record's Windows steps that kept a change: a step whose changes are all graphics driver changes is a GPU step; any other is a Windows step (a step that kept both
    /// kinds counts once on each side, so the record reads as mixed). Steps that kept nothing are not counted.
    /// </summary>
    public static RunContent Of(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        int windows = 0, gpu = 0;
        foreach (var step in run.WindowsSteps.Where(s => s.Changes.Count > 0))
        {
            var gpuChanges = step.Changes.Count(c => c.Kind == ChangeKind.GpuFeature);
            gpu += gpuChanges > 0 ? 1 : 0;
            windows += gpuChanges < step.Changes.Count ? 1 : 0;
        }

        return new RunContent(windows, gpu);
    }
}
