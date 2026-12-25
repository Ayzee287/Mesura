namespace Mesura.Core.Windows;

/// <summary>Which kind of setting a recorded change touched.</summary>
public enum ChangeKind
{
    Registry,
    Service,
    Feature,
    PowerScheme,

    /// <summary>A power scheme the run installed (from Windows' template); undoing it deletes the scheme.</summary>
    PowerSchemeCreated,

    /// <summary>A power setting's AC value in a scheme (<see cref="RecordedChange.Scheme"/>, subgroup in Path, setting in Name).</summary>
    PowerSetting,

    /// <summary>A Windows scheduled task turned on or off (its full path in Path; <c>Enabled</c>/<c>Disabled</c>).</summary>
    Task,

    /// <summary>A global TCP/IP setting (its netsh name in Name; netsh's words, such as <c>normal</c> or <c>enabled</c>).</summary>
    TcpGlobal,

    /// <summary>A setting changed through a Windows tool (<see cref="SystemSetting"/>: kind in Path, name in Name, its allowed words in Before/After).</summary>
    SystemSetting,

    /// <summary>
    /// A packaged app removed for the user (package name in Name, full name in Path). Undoing it registers the app again
    /// from Windows' staged copy; where none is left, the Store has to reinstall it.
    /// </summary>
    Appx,

    /// <summary>An advanced property of one network adapter (interface GUID in Path, registry keyword in Name, its registry values in Before/After).</summary>
    AdapterProperty,

    /// <summary>A protocol binding of one adapter (interface GUID in Path, component id in Name; <c>True</c>/<c>False</c>).</summary>
    AdapterBinding,

    /// <summary>One adapter's "allow the computer to turn off this device" switch (interface GUID in Path; <c>True</c>/<c>False</c>).</summary>
    AdapterPower,

    /// <summary>
    /// A GPU driver switch (maker and feature in Name as <c>amd antilag</c>, the id of the GPU writer's own record in Path, <c>on</c>/<c>off</c> in Before/After). Undoing it
    /// gives that record to the GPU writer, which puts back the switch and what the driver changed beside it.
    /// </summary>
    GpuFeature,

    /// <summary>
    /// One token inside a shared string value (1.0 P5, <see cref="RegistryTokenSetting"/>): Hive, Path and Name locate the value, Before and After are the whole raw string before and
    /// after (<c>null</c>: no value), and <see cref="RecordedChange.Token"/>, <see cref="RecordedChange.TokenBefore"/> and <see cref="RecordedChange.TokenAfter"/> the token and its
    /// own values. Undoing it puts back the whole string when nothing changed since, only the token when other tokens did, and nothing when the token itself was changed (research 04 E.2).
    /// </summary>
    RegistryToken,
}

/// <summary>
/// One setting a run changed, with its exact value before and after, so a revert restores the before-image instead of
/// an assumed default. <see cref="Before"/> is <c>null</c> when a registry value didn't exist (a revert deletes it).
/// For a service it is the <c>Start</c> number, for a feature or a scheduled task <c>Enabled</c>/<c>Disabled</c>, for
/// power the scheme GUID.
/// <see cref="RegistryKind"/> is the before value's type and <see cref="WrittenKind"/> the type written;
/// <see cref="KeyCreated"/> says the run created the registry key, so undoing it removes the key if it is left empty.
/// 1.0 F0 (F0-01): a GPU change also keeps <see cref="DriverVersion"/> and <see cref="GpuIdentity"/>, the driver version and PCI identity of the gaming adapter the change was read on, when
/// both were known; drift compares them with the same adapter's now. Records made before 1.0 F0 have neither, and read as "not recorded" (never as a driver change).
/// </summary>
public sealed record RecordedChange(
    ChangeKind Kind,
    string Target,
    string? Hive,
    string? Path,
    string? Name,
    RegistryKind? RegistryKind,
    string? Before,
    string? After,
    RegistryKind? WrittenKind = null,
    bool KeyCreated = false,
    string? UserSid = null,
    string? Scheme = null,
    bool Dc = false,
    string? Token = null,
    string? TokenBefore = null,
    string? TokenAfter = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? DriverVersion = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? GpuIdentity = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool PendingRestart = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool LeftForUndo = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? WrittenUtc = null)
{
    // PendingRestart (1.0 F3, F3-04; P7 D4): the GPU writer said the driver took the change but applies it only at the next restart (AMD SmartAccess Memory), so a reading may still show the state
    // from before. Until then that state is Mesura's change waiting, not a change made by someone else: Undo still reaches it and the drift model says it waits. Absent in records before 1.0 F3.
    //
    // LeftForUndo (1.0 F3, F3-05): set only by recovery, on an AMD Anti-Lag or frame-rate-target change of an interrupted run whose switch read as before while the writer's own record still says
    // Written (RecoverySettlement's LeftForUndo). The switch alone doesn't show whether the write moved the settings beside it (Chill, Boost, Enhanced Sync, the target and its value), so the change
    // is kept in the run's record for Undo, which reaches the writer's own undo although the switch reads as before; the writer reads the whole group and puts back what differs. Never set by an
    // apply or an undo, and absent in records before 1.0 F3.
    //
    // WrittenUtc (2026-12-25): when the sitting that made the change ended, set only as a setup's sittings become one record (SetupRun.Then). With another run between two sittings, the record's own times
    // don't say which of the two wrote a setting last. Absent in the record of one sitting, whose own time is the change's, in older records and in what an undo writes.

    /// <summary>Whether restoring this change needs elevation, by the same rule applying it did.</summary>
    public bool NeedsElevation => Kind switch
    {
        ChangeKind.Registry or ChangeKind.RegistryToken => RegistrySetting.NeedsElevationFor(Hive ?? "", Path ?? ""),
        ChangeKind.PowerScheme => false,
        _ => true,
    };
}

/// <summary>What happened to one operation in an apply or revert run.</summary>
public enum WindowsOpStatus
{
    Applied,
    AlreadyApplied,
    Inapplicable,
    NeedsElevation,

    /// <summary>Per-user settings whose user couldn't be established, or a revert for a different user: not touched.</summary>
    Blocked,
    Failed,
    Unknown,
    Manual,
    Observation,
    Reverted,

    /// <summary>
    /// A revert left every setting of the operation alone: each already reads as before, changed again since the run (the user's newer choice wins), is no longer on
    /// this PC, or couldn't be read (<see cref="WindowsOpOutcome.Left"/> says which).
    /// </summary>
    RevertSkipped,
}

/// <summary>The result of one operation, with the changes it made.</summary>
/// <param name="Failure">
/// Why a failed operation failed, as one of the <see cref="WindowsFailure"/> codes, when that is known (product quality, Phase 1, MQ-07): the window words it in the
/// user's language and the raw tool text stays in <see cref="Detail"/>. <c>null</c> when unclassified and in records made before it existed.
/// </param>
public sealed record WindowsOpOutcome(
    string OperationId,
    string Name,
    WindowsOpStatus Status,
    string Detail,
    Activation Activation,
    IReadOnlyList<RecordedChange> Changes,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Failure = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LeftChange>? Left = null)
{
    public bool Ok => Status is not (WindowsOpStatus.Failed or WindowsOpStatus.NeedsElevation or WindowsOpStatus.Unknown or WindowsOpStatus.Blocked);
}

/// <summary>
/// A setting an undo left as it is, and why (product quality, Phase 2): it already reads as before the run, it was changed since, the device or the driver's setting
/// isn't on this PC now (an adapter removed, replaced or reinstalled under a new identity), or it couldn't be read now. Kept in the undo's record; <c>null</c> in
/// records made before it existed.
/// </summary>
public sealed record LeftChange(string Target, string Why);

/// <summary>The reasons a <see cref="LeftChange"/> gives; each says only what a reading showed.</summary>
public static class LeftReason
{
    /// <summary>The setting reads as it did before the run: already put back (or the run's change was undone by someone else).</summary>
    public const string AlreadyBack = "already-back";

    /// <summary>The setting reads a third value: changed since the run. The newer choice wins.</summary>
    public const string Changed = "changed";

    /// <summary>The device, or the driver's setting, isn't on this PC now: nothing can be written to it.</summary>
    public const string Gone = "gone";

    /// <summary>The setting couldn't be read now: nothing was written blind, and Undo can be run again.</summary>
    public const string Unreadable = "unreadable";

    public static IReadOnlyList<string> All { get; } = [AlreadyBack, Changed, Gone, Unreadable];
}

/// <summary>
/// Why a Windows change failed, as a short code kept in the record (<see cref="WindowsOpOutcome.Failure"/>). A code says only what the evidence shows: a tool's
/// own error category or Mesura's reading after the write, never a guess from the wording of a message (tools word their errors in the display language).
/// </summary>
public static class WindowsFailure
{
    /// <summary>The write was accepted, but a new reading shows another value (a policy, the driver or Windows kept or reset it).</summary>
    public const string NotKept = "not-kept";

    /// <summary>Windows or the driver reported the setting as not supported or not present here.</summary>
    public const string NotSupported = "not-supported";

    /// <summary>Windows or the driver refused the value as invalid.</summary>
    public const string ValueRefused = "value-refused";

    /// <summary>Access was denied.</summary>
    public const string AccessDenied = "access-denied";

    /// <summary>A network adapter didn't come back up after the change.</summary>
    public const string AdapterNotBack = "adapter-not-back";

    /// <summary>The tool didn't finish in time and was stopped.</summary>
    public const string TimedOut = "timed-out";

    /// <summary>The tool failed for a reason it didn't classify (its own text is in the detail).</summary>
    public const string ToolFailed = "tool-failed";

    /// <summary>
    /// The current value couldn't be read, or reads as something Mesura couldn't give back (a tool's output in another display language, product quality S-03),
    /// so there is no before-image and nothing was written.
    /// </summary>
    public const string Unreadable = "unreadable";
}

/// <summary>
/// A Windows write that failed, with what is known about why (<see cref="WindowsFailure"/>) and the tool's own text for the technical details. Thrown by the
/// writer (<c>WindowsWriter</c>) and by the engine's reading after a write; an <see cref="InvalidOperationException"/>, so every existing handler still catches it.
/// </summary>
public sealed class WindowsWriteException : InvalidOperationException
{
    public WindowsWriteException(string message, string failure, string? technical = null, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
        Technical = technical;
    }

    public WindowsWriteException()
        : this("A Windows write failed.", WindowsFailure.ToolFailed)
    {
    }

    public WindowsWriteException(string message)
        : this(message, WindowsFailure.ToolFailed)
    {
    }

    public WindowsWriteException(string message, Exception inner)
        : this(message, WindowsFailure.ToolFailed, null, inner)
    {
    }

    /// <summary>One of the <see cref="WindowsFailure"/> codes.</summary>
    public string Failure { get; }

    /// <summary>The tool's own error text (bounded, possibly in the display language), or <c>null</c>.</summary>
    public string? Technical { get; }

    /// <summary>The message with the tool's text after it, as the record's detail keeps it.</summary>
    public string WithTechnical => Technical is { Length: > 0 } t ? $"{Message} Windows said: {t}" : Message;
}
