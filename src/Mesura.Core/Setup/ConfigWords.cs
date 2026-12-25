namespace Mesura.Core.Setup;

/// <summary>
/// Which words the window uses for an app-settings import or its undo, as localisation keys, so that "nothing was written", "written, but not confirmed" and "written, but not what is
/// there now" never read alike (S-06). Pure: it reads only the record.
/// </summary>
public static class ConfigWords
{
    // One Vencord serves every Discord on the PC, so what has to be closed is each of them, not "Vencord".
    private const string Vencord = "vencord";

    /// <summary>What <see cref="Line"/> can return: words that follow the app's name.</summary>
    public static readonly IReadOnlyList<string> LineKeys = ["Activity.ConfigRunning", "Activity.ConfigNotConfirmed", "Activity.ConfigFailed", "Activity.ConfigNotHeld", "Activity.ConfigInterrupted"];

    /// <summary>Every key the functions below can return (each must be in both language tables).</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        "FollowUp.AppRunning", "FollowUp.AppRunning.Vencord", "FollowUp.UndoAppRunning", "FollowUp.UndoAppRunning.Vencord", "FollowUp.ConfigNotConfirmed", "FollowUp.ConfigNotConfirmed.Vencord", "FollowUp.ConfigUndoNotConfirmed",
        "FollowUp.ConfigUndoNotConfirmed.Vencord", "FollowUp.ConfigFailed", "FollowUp.ConfigNotHeld", "FollowUp.ConfigUndoNotHeld", "FollowUp.ConfigChangedSince", "FollowUp.ConfigInterrupted", "FollowUp.ConfigInterrupted.Vencord", "FollowUp.ConfigUndoInterrupted",
        "FollowUp.ConfigUndoInterrupted.Vencord",
        .. LineKeys, "Activity.ConfigImported", "Activity.ConfigRestored", "Activity.ConfigTried", "Activity.ConfigUndoTried",
        "Config.ConfirmNote", "Config.ConfirmNote.Vencord",
    ];

    /// <summary>Whether a run put settings back rather than set them.</summary>
    private static bool IsUndo(SetupRun run) => run.Operation is "undo" or "config-restore";

    /// <summary>What the user is told to do about an app's outcome, or <c>null</c> when nothing is left to say.</summary>
    public static string? FollowUp(SetupRun run, ConfigImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(outcome);
        var undo = IsUndo(run) ? "Undo" : "";
        return outcome.Status switch
        {
            _ when CutShort(run, outcome) => For(outcome.PortId, $"FollowUp.Config{undo}Interrupted"),
            ConfigImportStatus.SkippedAppRunning when outcome.NotConfirmed => For(outcome.PortId, $"FollowUp.Config{undo}NotConfirmed"),
            ConfigImportStatus.SkippedAppRunning => For(outcome.PortId, $"FollowUp.{undo}AppRunning"),
            ConfigImportStatus.Failed => outcome.Written.Count > 0 ? $"FollowUp.Config{undo}NotHeld" : "FollowUp.ConfigFailed",
            ConfigImportStatus.ChangedSince => "FollowUp.ConfigChangedSince",
            _ => null,
        };
    }

    /// <summary>Whether Mesura stopped after it had begun to write these settings: nothing looked at the result, so it is neither a success nor a failure that was seen.</summary>
    private static bool CutShort(SetupRun run, ConfigImportOutcome outcome) => run.WasInterrupted && outcome.Status == ConfigImportStatus.Failed && outcome.Written.Count > 0;

    /// <summary>An app's line in a run that didn't go through.</summary>
    public static string Line(SetupRun run, ConfigImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(outcome);
        return CutShort(run, outcome) ? "Activity.ConfigInterrupted"
            : outcome.Status == ConfigImportStatus.SkippedAppRunning
            ? outcome.NotConfirmed ? "Activity.ConfigNotConfirmed" : "Activity.ConfigRunning"
            : outcome.Written.Count > 0 ? "Activity.ConfigNotHeld" : "Activity.ConfigFailed";
    }

    /// <summary>The title of a <c>config-import</c> or <c>config-restore</c> run: "set up" and "restored" only when no app's settings failed or stayed unconfirmed.</summary>
    public static string Title(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var confirmed = run.Config.All(c => c.Status is not (ConfigImportStatus.SkippedAppRunning or ConfigImportStatus.Failed));
        return IsUndo(run)
            ? confirmed ? "Activity.ConfigRestored" : "Activity.ConfigUndoTried"
            : confirmed ? "Activity.ConfigImported" : "Activity.ConfigTried";
    }

    /// <summary>Whether a run set up at least one app's settings and could confirm it.</summary>
    public static bool AnyConfirmed(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.Config.Any(c => c.Status is ConfigImportStatus.Applied or ConfigImportStatus.Unchanged);
    }

    /// <summary>The question before a change: what to close first.</summary>
    public static string ConfirmNote(string portId) => For(portId, "Config.ConfirmNote");

    private static string For(string portId, string key) => string.Equals(portId, Vencord, StringComparison.OrdinalIgnoreCase) ? key + ".Vencord" : key;
}
