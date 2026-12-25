using Mesura.Core.Profiles;
using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>What a PC setup means for one packaged app on this PC.</summary>
public enum RemovalState
{
    /// <summary>The file says it was removed on the PC the setup was saved on, and it is installed here: it goes only when the user confirms this very app.</summary>
    CanRemove,

    /// <summary>The file says it was removed there; it isn't on this PC.</summary>
    NotHere,

    /// <summary>
    /// Installed here, and the setup only names a setting or a level that would remove it: the file doesn't say that it was ever on the other PC and removed there. Files up to 1.0.0 listed apps
    /// that were never installed the same way. It stays, whatever the user confirms.
    /// </summary>
    NotSaid,

    /// <summary>It can't be read here, or isn't an app this version removes. It stays.</summary>
    CantTell,
}

/// <summary>One packaged app a PC setup names, directly or through a level, and what may happen to it here.</summary>
/// <param name="Operation">The catalog's entry that removes it, or <c>null</c> when no entry does.</param>
/// <param name="Reason">Why it can't be told, in the engine's words.</param>
public sealed record AppRemoval(WindowsOperation? Operation, string Package, RemovalState State, string? Reason = null)
{
    /// <summary>
    /// Splits what a PC setup resolves to on this PC into the settings it applies and the apps it might remove, so no removal is ever applied as a setting among others: the file must say that
    /// the app was removed on the PC it was saved on (<see cref="SetupProfile.RemovedApps"/>), and the user must confirm it here.
    /// </summary>
    public static (IReadOnlyList<WindowsOperation> Settings, IReadOnlyList<AppRemoval> Removals) Split(SetupProfile profile, WindowsResolution resolution, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(context);
        var entries = resolution.Operations.Where(o => o.AppxSettings.Count > 0).ToList();
        var said = profile.RemovedApps.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var removals = new List<AppRemoval>();
        foreach (var app in said)
        {
            if (Removing(entries, app) is { } entry)
            {
                removals.Add(Here(entry, app, context));
            }
            else if (Removing(context.Catalog.Operations, app) is null)
            {
                removals.Add(new AppRemoval(null, app, RemovalState.CantTell, "No entry of this version removes this app."));
            }

            // Otherwise the entry isn't for this PC's hardware (Game Bar on a two-die X3D): it is named with its reason among what is left out (WindowsResolution.NotHere).
        }

        foreach (var entry in entries)
        {
            foreach (var app in entry.AppxSettings.Select(a => a.Name).Where(a => !said.Contains(a, StringComparer.OrdinalIgnoreCase)))
            {
                if (Here(entry, app, context) is { State: RemovalState.CanRemove } installed)
                {
                    removals.Add(installed with { State = RemovalState.NotSaid });
                }
            }
        }

        return ([.. resolution.Operations.Where(o => o.AppxSettings.Count == 0)], removals);
    }

    /// <summary>The operations that remove the confirmed apps and nothing else: each entry narrowed to the packages that may go here and were confirmed.</summary>
    public static IReadOnlyList<WindowsOperation> Confirmed(IEnumerable<AppRemoval> removals, IReadOnlySet<string> confirmed)
    {
        ArgumentNullException.ThrowIfNull(removals);
        ArgumentNullException.ThrowIfNull(confirmed);
        return [.. removals.Where(r => r is { State: RemovalState.CanRemove, Operation: not null } && confirmed.Contains(r.Package, StringComparer.OrdinalIgnoreCase))
            .GroupBy(r => r.Operation!.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().Operation! with { Appx = [.. g.Select(r => new AppxSetting(r.Package))] })];
    }

    private static WindowsOperation? Removing(IEnumerable<WindowsOperation> operations, string app) =>
        operations.FirstOrDefault(o => o.AppxSettings.Any(a => a.Name.Equals(app, StringComparison.OrdinalIgnoreCase)));

    private static AppRemoval Here(WindowsOperation entry, string app, PlanningContext context)
    {
        var alone = WindowsEvaluator.Evaluate(entry with { Appx = [new AppxSetting(app)] }, context.Reader);
        return alone.State switch
        {
            OperationState.NotApplied => new AppRemoval(entry, app, RemovalState.CanRemove),
            OperationState.Applied => new AppRemoval(entry, app, RemovalState.NotHere),
            _ => new AppRemoval(entry, app, RemovalState.CantTell, alone.Reason),
        };
    }
}
