using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.App;

/// <summary>
/// Something a PC setup does here only when the user ticks it: an app to remove, or a setting an older Mesura saved without knowing whether anybody chose it. Never ticked by itself.
/// </summary>
/// <param name="key">What the run is told: the app's package name or the setting's id.</param>
/// <param name="label">What happens, in one line.</param>
/// <param name="cost">What goes or changes with it, in the catalog entry's own words.</param>
public sealed class PlanChoice(string key, string label, string cost) : Observable
{
    private bool _ticked;

    public static PlanChoice Remove(AppRemoval removal) =>
        new(removal.Package, Loc.Format("Profiles.RemoveThis", AppRemovalWords.Name(removal.Operation, removal.Package)), removal.Operation is { } operation ? Loc.Limitations(operation) : "")
        {
            Package = removal.Package,
        };

    public static PlanChoice Apply(WindowsOperation operation) => new(operation.Id, Loc.Name(operation), Loc.Limitations(operation));

    public string Key { get; } = key;

    public string Label { get; } = label;

    public string Cost { get; } = cost;

    /// <summary>The app's package name, shown under its description; empty for a setting.</summary>
    public string Package { get; private init; } = "";

    public bool Ticked
    {
        get => _ticked;
        set => Set(ref _ticked, value);
    }

    /// <summary>What assistive technology reads for the list item (otherwise the type name).</summary>
    public override string ToString() => Label;
}
