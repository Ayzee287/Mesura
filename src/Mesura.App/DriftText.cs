using System.Globalization;
using Mesura.Core.Windows;

namespace Mesura.App;

/// <summary>
/// 1.0 F1 (F1-02): a drift finding in the user's language, the same words on the Graphics page and in the Optimize plan. The finding's state comes from the F0 drift model; a cause is worded only
/// where the model has evidence for it (a changed driver version on the same card); what is offered is only Undo in Activity or a new plan, and the line says nothing changes on its own.
/// </summary>
public static class DriftText
{
    /// <summary>The finding's line: which setting, from which run, what is known now, and what the user can do.</summary>
    public static string Line(DriftFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var name = Name(finding.OperationId);
        var first = finding.Drifts[0];
        var text = finding.Code switch
        {
            DriftFindings.Changed => Loc.Format($"Drift.Finding.{finding.Code}", name, Value(first.Change.Kind == ChangeKind.RegistryToken ? first.Change.TokenAfter : first.Change.After), Value(first.Live)),
            DriftFindings.BackToBefore => Loc.Format($"Drift.Finding.{finding.Code}", name, Value(first.Live))
                + (ChangeDriftWords.Driver(first) is { } driver ? (driver.Args.Count > 0 ? Loc.Format(driver.Key, [.. driver.Args]) : Loc.Get(driver.Key)) : ""),
            DriftFindings.LikelyReset => Loc.Format($"Drift.Finding.{finding.Code}", name, Value(first.Live), first.Evidence?.DriverAtChange ?? "?", first.Evidence?.DriverNow ?? "?"),
            _ => Loc.Format($"Drift.Finding.{finding.Code}", name),
        };

        var when = finding.RunStarted is { } at ? " " + Loc.Format("Drift.Finding.Run", at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)) : "";
        var offers = finding.Offers.Count == 2 ? Loc.Get("Drift.Offer.Both")
            : finding.Offers.Contains(DriftOffer.UndoRun) ? Loc.Get("Drift.Offer.UndoRun")
            : Loc.Get("Drift.Offer.Replan");
        return text + when + " " + offers;
    }

    /// <summary>The operation's name in the user's language, a held-back one included.</summary>
    public static string Name(string operationId) =>
        WindowsCatalog.Full.ById(operationId) is { } op ? Loc.Name(op) : operationId;

    /// <summary>A recorded or read value in words: on, off and "not set" in the user's language; anything else (a number, a driver value) as it is.</summary>
    public static string Value(string? value) => value switch
    {
        null => Loc.Get("Drift.Value.None"),
        "on" or "1" => Loc.Get("Graphics.Token.On"),
        "off" or "0" => Loc.Get("Graphics.Token.Off"),
        "absent" => Loc.Get("Graphics.Nvidia.NotSet"),
        _ when value.StartsWith("on:", StringComparison.Ordinal) => Loc.Format("Graphics.Amd.OnAt", value[3..]),
        _ when value.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 => value[(colon + 1)..],
        _ => value,
    };
}
