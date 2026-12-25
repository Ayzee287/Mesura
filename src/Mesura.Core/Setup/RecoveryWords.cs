namespace Mesura.Core.Setup;

/// <summary>
/// Which sentences the window says when it found a run that never finished, as localisation keys with their count (<c>null</c>: a text without one). Pure: it reads only the rebuilt records and
/// how many Windows and driver changes were found. Settings, an AMD setting left for undo and apps' settings files are said apart, because Undo means something else for each.
/// </summary>
public static class RecoveryWords
{
    /// <summary>Every key <see cref="For"/> can return.</summary>
    public static readonly IReadOnlyList<string> Keys = ["Recovery.Found", "Recovery.LeftForUndo", "Recovery.LeftForUndoOnly", "Recovery.Config"];

    /// <param name="found">The Windows and driver changes found in place or not to be told, over all the records.</param>
    public static IReadOnlyList<(string Key, int? Count)> For(IReadOnlyList<SetupRun> records, int found)
    {
        ArgumentNullException.ThrowIfNull(records);
        var words = new List<(string, int?)>();

        // 1.0 F3 (F3-05 corrective): a GPU change kept for Undo although its switch reads as before is never counted among the changes "still holding the value the run wrote".
        var kept = InterruptedChanges.Of(records);
        if (kept is { Kept: > 0, Shape: InterruptedShape.LeftForUndoOnly })
        {
            words.Add(("Recovery.LeftForUndoOnly", null));
        }
        else if (kept.Kept > 0)
        {
            words.Add(("Recovery.Found", Math.Max(1, found - kept.LeftForUndo)));
            if (kept.Shape == InterruptedShape.Mixed)
            {
                words.Add(("Recovery.LeftForUndo", null));
            }
        }

        if (records.Any(r => r.Config.Any(c => c.Written.Count > 0)))
        {
            words.Add(("Recovery.Config", null));
        }

        return words;
    }
}
