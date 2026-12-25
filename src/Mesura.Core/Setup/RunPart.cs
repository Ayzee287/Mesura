using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>
/// What one run did to Windows at one time. A setup of several sittings has a single record whose start lies before the runs made between its sittings, so the order of the records doesn't say what
/// came last; the times of their changes do (<see cref="RecordedChange.WrittenUtc"/>, kept only by such a setup).
/// </summary>
/// <param name="Run">The whole record.</param>
/// <param name="At">When: the run's start, or the end of the sitting for changes a later sitting's record keeps apart.</param>
/// <param name="Steps">The run's Windows steps with only the changes made then.</param>
public sealed record RunPart(SetupRun Run, string At, IReadOnlyList<WindowsOpOutcome> Steps)
{
    /// <summary>The runs in the order in which they changed Windows, a setup of several sittings once for each of them.</summary>
    public static IReadOnlyList<RunPart> InOrder(IEnumerable<SetupRun> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return [.. history.SelectMany(Of).OrderBy(p => p.At, StringComparer.Ordinal).ThenBy(p => p.Run.Id, StringComparer.Ordinal)];
    }

    private static IEnumerable<RunPart> Of(SetupRun run)
    {
        var times = run.WindowsSteps.SelectMany(s => s.Changes).Select(c => c.WrittenUtc).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (times.Count == 0)
        {
            return [new RunPart(run, run.StartedUtc, run.WindowsSteps)];
        }

        // What wrote nothing, or has no time of its own, belongs to the start.
        var rest = run.WindowsSteps.Where(s => s.Changes.Count == 0 || s.Changes.Any(c => c.WrittenUtc is null)).Select(s => s with { Changes = [.. s.Changes.Where(c => c.WrittenUtc is null)] }).ToList();
        return times.Select(time => new RunPart(run, time, [.. run.WindowsSteps.Select(s => s with { Changes = [.. s.Changes.Where(c => c.WrittenUtc == time)] }).Where(s => s.Changes.Count > 0)]))
            .Prepend(new RunPart(run, run.StartedUtc, rest)).Where(p => p.Steps.Count > 0);
    }
}
