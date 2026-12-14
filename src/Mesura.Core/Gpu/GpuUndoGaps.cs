namespace Mesura.Core.GpuControl;

/// <summary>Why one setting of an AMD change isn't confirmed back after an undo (1.0 F3, F3-05).</summary>
public enum GpuUndoGapKind
{
    /// <summary>A new reading shows it, and it differs from the state recorded before the change.</summary>
    Differs,

    /// <summary>A new reading doesn't show it (the read-back failed, or the member wasn't read), so it isn't confirmed.</summary>
    Unread,
}

/// <summary>One setting an undo didn't confirm. <paramref name="Member"/> is one of the <see cref="GpuUndoGaps"/> member names.</summary>
public sealed record GpuUndoGap(string Member, GpuUndoGapKind Kind);

/// <summary>
/// 1.0 F3 (F3-05): what an AMD writer record says was not confirmed back after its undo, from the record alone (the state before, and what the writer's new session read after the undo): the
/// switch itself, the frame rate target's value, and each member of the group recorded beside it (Chill, Boost, Enhanced Sync, the frame rate target and its value, Anti-Lag). The same rule the
/// writer's own "put back" decision uses: a member recorded with a state must read that state again. Pure: nothing is read from a driver here; the window words the result.
/// </summary>
public static class GpuUndoGaps
{
    /// <summary>The member name for the frame rate target's value (beside its switch, which is <c>FrameRateTarget</c>).</summary>
    public const string FrameRateTargetValue = "FrameRateTargetValue";

    /// <summary>
    /// The settings the record's last undo did not confirm, switch first. Empty when the record says the change is put back (or was never written), and for a record that doesn't show an undo's
    /// read-back yet (no state after it): nothing is claimed either way then.
    /// </summary>
    public static IReadOnlyList<GpuUndoGap> Of(GpuChangeRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Status is not (GpuChangeStatus.RevertIncomplete or GpuChangeStatus.Failed))
        {
            return [];
        }

        var gaps = new List<GpuUndoGap>();
        var main = record.Feature.ToString();
        if (record.After is not { } after)
        {
            gaps.Add(new(main, GpuUndoGapKind.Unread));
        }
        else
        {
            Compare(main, record.Before, after, gaps, value: record.Feature == GpuFeature.FrameRateTarget ? FrameRateTargetValue : null);
            if (record.Feature == GpuFeature.AntiLag && record.Before.Level is { } level && after.Level != level && !gaps.Any(g => g.Member == main))
            {
                gaps.Add(new(main, after.Level is null ? GpuUndoGapKind.Unread : GpuUndoGapKind.Differs));   // the writer's own check compares Anti-Lag's level too
            }
        }

        foreach (var (name, before) in record.RelatedBefore)
        {
            var value = name == nameof(GpuFeature.FrameRateTarget) ? FrameRateTargetValue : null;
            if (record.RelatedAfter is null || !record.RelatedAfter.TryGetValue(name, out var now))
            {
                if (before.Enabled is not null)
                {
                    gaps.Add(new(name, GpuUndoGapKind.Unread));
                }

                if (value is not null && before.Value is not null)
                {
                    gaps.Add(new(value, GpuUndoGapKind.Unread));
                }

                continue;
            }

            Compare(name, before, now, gaps, value);
        }

        return gaps;
    }

    private static void Compare(string name, GpuFeatureState before, GpuFeatureState now, List<GpuUndoGap> gaps, string? value)
    {
        if (before.Enabled is { } was)
        {
            if (now.Enabled is not { } isNow)
            {
                gaps.Add(new(name, GpuUndoGapKind.Unread));
            }
            else if (isNow != was)
            {
                gaps.Add(new(name, GpuUndoGapKind.Differs));
            }
        }

        if (value is not null && before.Value is { } wasValue)
        {
            if (now.Value is not { } isValue)
            {
                gaps.Add(new(value, GpuUndoGapKind.Unread));
            }
            else if (isValue != wasValue)
            {
                gaps.Add(new(value, GpuUndoGapKind.Differs));
            }
        }
    }
}
