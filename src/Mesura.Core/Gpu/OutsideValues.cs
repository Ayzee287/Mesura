using Mesura.Core.Windows;

namespace Mesura.Core.GpuControl;

/// <summary>
/// 1.0 F2 (F2-01, OD-1 = B): whether a planned NVIDIA change replaces a value set outside Mesura, so the window's details and confirmation say so in the same screen (no second dialog), and only then:
/// <list type="bullet">
/// <item>shown when the setting holds a user value or NVIDIA's predefined value that differs from Mesura's;</item>
/// <item>hidden when it is not set or only inherited (nothing set outside Mesura is replaced), and when the value is Mesura's own (the newest record of Mesura's for that setting and profile is
/// applied and wrote exactly this value).</item>
/// </list>
/// Pure: the readings and records are given.
/// </summary>
public static class OutsideValues
{
    /// <summary>Whether the value in <paramref name="now"/> is Mesura's own, from Mesura's NVIDIA change records (any order; untrustworthy records count for nothing).</summary>
    public static bool OwnedByMesura(IEnumerable<NvidiaChangeRecord?> records, DrsSettingDefinition setting, string profile, DrsSettingState? now)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(setting);
        if (now is not { Kind: DrsStateKind.UserValue, Value: { } value })
        {
            return false;
        }

        var newest = records
            .Where(r => r is not null && r.SettingId == setting.Id && string.Equals(r.Profile, profile, StringComparison.Ordinal) && DrsRules.IsTrustworthy(r, out _, out _)
                && r.Status is GpuChangeStatus.Applied or GpuChangeStatus.Reverted or GpuChangeStatus.RevertIncomplete)
            .OrderBy(r => r!.Id, StringComparer.Ordinal)
            .LastOrDefault();
        return newest is { Status: GpuChangeStatus.Applied } && newest.Requested == value;
    }

    /// <summary>A Base Profile state word of a reading (<c>user:1</c>, <c>predefined:5</c>, <c>inherited:5</c>, <c>absent</c>) as a state; <c>null</c> for anything else.</summary>
    public static DrsSettingState? ParseState(string? state)
    {
        if (state == "absent")
        {
            return DrsSettingState.Absent;
        }

        var colon = state?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (colon <= 0 || !uint.TryParse(state![(colon + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        return state[..colon] switch
        {
            "user" => DrsSettingState.User(value),
            "predefined" => new DrsSettingState(DrsStateKind.PredefinedHere, value, 2),
            "inherited" => new DrsSettingState(DrsStateKind.Inherited, value, 1),
            _ => null,
        };
    }

    /// <summary>
    /// The NVIDIA settings of an evaluated operation whose change would replace a value set outside Mesura (each as its GPU setting name, <c>nvidia power-mode</c>); empty when none would. Only items
    /// that will be written count (not already as wanted), with a reading of their own.
    /// </summary>
    public static IReadOnlyList<string> Replaced(OperationEvaluation evaluation, IReadOnlyCollection<NvidiaChangeRecord?> records)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        ArgumentNullException.ThrowIfNull(records);
        var found = new List<string>();
        foreach (var item in evaluation.Items)
        {
            if (item.Matches || item.Setting is not { } name || !name.StartsWith(GpuSetting.Nvidia + " ", StringComparison.OrdinalIgnoreCase)
                || DrsSettings.ByKey(name[(GpuSetting.Nvidia.Length + 1)..]) is not { } setting || ParseState(item.RawState) is not { } now)
            {
                continue;
            }

            if (now.Kind is DrsStateKind.UserValue or DrsStateKind.PredefinedHere && ParseState(item.RawDesired)?.Value != now.Value
                && !OwnedByMesura(records, setting, NvidiaChangeRecord.BaseProfile, now))
            {
                found.Add(name);
            }
        }

        return found;
    }
}
