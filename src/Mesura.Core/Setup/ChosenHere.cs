using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>
/// What somebody chose on this PC through Mesura, told from its history: what a saved PC setup may carry of the settings that can also read as applied by chance. How the PC reads now is never
/// taken for a choice: an app that was never installed reads as removed.
/// </summary>
public static class ChosenHere
{
    /// <summary>The operations a run applied, or was asked for and found already so, and no later undo took back.</summary>
    public static IReadOnlySet<string> Operations(IEnumerable<SetupRun> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in RunPart.InOrder(history))
        {
            var undo = IsUndo(part.Run);
            foreach (var step in part.Steps)
            {
                if (undo)
                {
                    chosen.Remove(step.OperationId); // whatever the undo managed: the choice was taken back
                }
                else if (step.Status is WindowsOpStatus.Applied or WindowsOpStatus.AlreadyApplied)
                {
                    chosen.Add(step.OperationId);
                }
            }
        }

        return chosen;
    }

    /// <summary>
    /// The packaged apps Mesura really removed here for this user, by package name, that are still gone and whose removal nobody took back. Stricter than <see cref="Operations"/>: an app a run
    /// found already missing was never on this PC, so removing it was never a choice, and an entry that removes several apps counts only for those that were there. An app that can't be read now
    /// isn't in it.
    /// </summary>
    public static IReadOnlyList<string> RemovedApps(IEnumerable<SetupRun> history, ISystemReader reader)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(reader);
        var removed = new List<(string App, string OperationId)>();
        foreach (var part in RunPart.InOrder(history))
        {
            var undo = IsUndo(part.Run);
            foreach (var step in part.Steps)
            {
                if (undo)
                {
                    removed.RemoveAll(r => r.OperationId.Equals(step.OperationId, StringComparison.OrdinalIgnoreCase));
                    continue;
                }

                foreach (var change in step.Changes.Where(c => c is { Kind: ChangeKind.Appx, Name.Length: > 0, After: "removed" }
                    && (c.UserSid is null || string.Equals(c.UserSid, reader.User.Sid, StringComparison.OrdinalIgnoreCase))))
                {
                    if (!removed.Any(r => r.App.Equals(change.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        removed.Add((change.Name!, step.OperationId));
                    }
                }
            }
        }

        return [.. removed.Select(r => r.App).Where(app => reader.ReadAppxPackages(app) is { Count: 0 })];
    }

    private static bool IsUndo(SetupRun run) => run.Operation is "windows-revert" or "undo";
}
