using Mesura.Core.GpuControl;
using Mesura.Core.Windows;

namespace Mesura.App;

/// <summary>
/// One Graphics setting on the Graphics page (1.0 F7-01, research 07 H.1 #4): the shared reading of its catalog operation (<see cref="SettingRow"/>, the same one Optimize and All settings show), with
/// what the page says about it: what it changes now and what it would set, why, what it costs, whether it needs a restart, the evidence class, how far it is validated on real hardware (OD-5), and the
/// OD-1 and OD-6 notes. Ticking it here is the page's own choice; it doesn't tick the setting on another page.
/// </summary>
public sealed class GraphicsSettingItem : Observable
{
    private bool _included;
    private bool _expanded;

    public GraphicsSettingItem(SettingRow row, GraphicsFunction function)
    {
        Row = row;
        Function = function;
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SettingRow.CanSelect) or "" && !row.CanSelect)
            {
                Included = false;
            }

            Raise(string.Empty);
        };
    }

    public SettingRow Row { get; }

    public GraphicsFunction Function { get; }

    public string Id => Row.Id;

    public string Name => Row.Name;

    /// <summary>What assistive technology reads for this item: its display name, never the type name.</summary>
    public override string ToString() => Name;

    /// <summary>Why it is offered: the catalog's description.</summary>
    public string Why => Row.Summary;

    /// <summary>Each value as it is now and as Mesura would set it (the evaluator's reading).</summary>
    public IReadOnlyList<string> Changes => Row.Changes;

    /// <summary>What it costs or gives up (the catalog's limitations; the validation status has its own line).</summary>
    public string TradeOff => Loc.PlainLimitations(Row.Operation);

    public bool NeedsRestart => Row.NeedsRestart;

    public string Evidence => Row.BenefitText;

    /// <summary>How far the writer is validated (OD-5): the graphics validation sentence for a driver writer; a Windows setting says it is written as in All settings.</summary>
    public string Validation => GraphicsValidation.For(Id) is { } entry ? Loc.Validation(entry) : Loc.Get("Graphics.Item.WindowsWriter");

    /// <summary>OD-1: said only when a value set outside Mesura would be replaced.</summary>
    public string OutsideNote => Row.OutsideValueNote;

    /// <summary>OD-6: power, heat and battery, for NVIDIA's maximum-performance mode and Low Latency.</summary>
    public string PowerNote => GraphicsFunctions.HasPowerNotice(Id) ? Loc.Get("Graphics.Item.PowerNotice") : "";

    /// <summary>The state in words, with the short reason when it can't be applied here.</summary>
    public string StateText => Row.CardReason.Length > 0 ? $"{Row.StateText} · {Row.CardReason}" : Row.StateText;

    public string StateTone => Row.StateTone;

    /// <summary>Whether it can be ticked: it applies here and is not already in place.</summary>
    public bool CanInclude => Row.CanSelect;

    public bool Included
    {
        get => _included;
        set
        {
            var next = value && CanInclude;
            if (_included != next)
            {
                _included = next;
                Raise();
                IncludedChanged?.Invoke();
            }
        }
    }

    public bool Expanded
    {
        get => _expanded;
        set => Set(ref _expanded, value);
    }

    public event Action? IncludedChanged;
}

/// <summary>A group of the Graphics page's settings, by what they are for (07 H.1 #3).</summary>
public sealed class GraphicsSettingGroup(GraphicsFunction function, IReadOnlyList<GraphicsSettingItem> items)
{
    public GraphicsFunction Function { get; } = function;

    public string Title => Loc.Get($"Graphics.Function.{Function}");

    public IReadOnlyList<GraphicsSettingItem> Items { get; } = items;

    /// <summary>What assistive technology reads for this group: its title.</summary>
    public override string ToString() => Title;
}

/// <summary>A program of the driver profile a game uses, as the per-game section lists it.</summary>
public sealed record GraphicsGameProgram(string Text)
{
    public override string ToString() => Text;
}
