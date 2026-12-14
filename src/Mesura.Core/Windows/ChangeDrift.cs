using Mesura.Core.GpuControl;
using Mesura.Core.Setup;

namespace Mesura.Core.Windows;

/// <summary>Where a change Mesura made stands now (1.0 F0, F0-01; research 06 G.6), read afresh and never acted on: no state writes anything.</summary>
public enum DriftState
{
    /// <summary>The setting holds what Mesura wrote.</summary>
    AsSet,

    /// <summary>
    /// The setting holds what it held before Mesura's change again. Nothing tells why: a driver reset, a driver update and a change made by hand look the same, so no cause is claimed.
    /// </summary>
    BackToBefore,

    /// <summary>Back to the value from before, with evidence of a reset: the driver's version differs from the one the change was made under. Only with that evidence.</summary>
    LikelyReset,

    /// <summary>The setting reads clearly, and holds neither what Mesura wrote nor what was there before: it was changed since (a confirmed mismatch, its cause unknown).</summary>
    ChangedExternally,

    /// <summary>The setting couldn't be read now. Nothing is assumed about it: never "off", never "default", never "as set".</summary>
    Unreadable,

    /// <summary>The driver no longer offers the setting, or its interface is gone.</summary>
    NoLongerSupported,

    /// <summary>The setting no longer belongs to this PC's situation: the GPU it was set on isn't the one games run on, or isn't there, or the driver's global profile changed.</summary>
    NoLongerApplicable,

    /// <summary>
    /// The setting holds what Mesura wrote, and a condition it was written under no longer holds (the variable-refresh set: one active display, on the gaming GPU, variable refresh on, the
    /// highest refresh rate, the limit worked out for the refresh rate now). <see cref="ChangeDrift.Conditions"/> names them.
    /// </summary>
    ConditionsChanged,

    /// <summary>A change kind this model doesn't read in detail, whose state can't be told (it is neither as written nor back as before).</summary>
    Unknown,

    /// <summary>
    /// 1.0 F3 (F3-04): the driver took Mesura's change for the next restart (AMD SmartAccess Memory), and the setting still reads as before. Not a return to the old value and not someone else's
    /// change; if Windows has restarted since, the driver didn't apply it.
    /// </summary>
    PendingRestart,

    /// <summary>
    /// 1.0 F3 (F3-05): Mesura stopped while writing this change (AMD Anti-Lag or the frame rate target), recovery kept it for undo, and the switch reads as before. Not a return to the old value
    /// and not someone else's change: the switch alone doesn't show whether the write moved the settings beside it, which only Undo reads. Never a finding.
    /// </summary>
    LeftForUndo,
}

/// <summary>A condition of a coordinated set that was read now, and whether it holds (<c>null</c>: it couldn't be read).</summary>
/// <param name="Code">One of the <see cref="ChangeDrift"/> condition codes.</param>
public sealed record DriftCondition(string Code, bool? Holds);

/// <summary>What is known about the graphics driver between a change and now (1.0 F0, F0-01). Only <see cref="Changed"/> can make a return to the old value a likely reset.</summary>
public enum DriverEvidence
{
    /// <summary>Not a GPU change: no driver is involved (a Windows graphics token).</summary>
    NotApplicable,

    /// <summary>The record has no driver version (made before 1.0 F0, or the adapter wasn't known by identity then).</summary>
    NotRecorded,

    /// <summary>The record has one, but the same adapter's version can't be read now.</summary>
    Unread,

    /// <summary>The record's adapter and the one read now are not the same (another PCI identity): the versions are not compared.</summary>
    OtherAdapter,

    /// <summary>The same adapter has the same driver version as when the change was made: whatever put the value back, it wasn't a driver update.</summary>
    Unchanged,

    /// <summary>The same adapter has another driver version now. That is evidence for a reset, not proof of one.</summary>
    Changed,
}

/// <summary>
/// The driver versions a change was made under and read now, for the same adapter. Without both, a return to the old value is never called a reset. Built from the record and the reading
/// (<see cref="For"/>); a caller may also give it (tests).
/// </summary>
public sealed record DriftEvidence(string? DriverAtChange, string? DriverNow)
{
    public bool DriverChanged => DriverAtChange is { Length: > 0 } then && DriverNow is { Length: > 0 } now && !string.Equals(then, now, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The evidence for one GPU change: the record's driver version and adapter identity against the reading's. Versions are compared only for the same adapter (same PCI identity, both read);
    /// anything missing says so and never counts as a change.
    /// </summary>
    public static (DriverEvidence Kind, DriftEvidence? Evidence) For(RecordedChange change, GpuFeatureReading reading)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(reading);
        if (change.DriverVersion is not { Length: > 0 } then || change.GpuIdentity is not { Length: > 0 } was)
        {
            return (DriverEvidence.NotRecorded, null);
        }

        if (reading.DriverVersion is not { Length: > 0 } now || reading.GpuIdentity is not { Length: > 0 } adapter)
        {
            return (DriverEvidence.Unread, null);
        }

        if (!string.Equals(was, adapter, StringComparison.OrdinalIgnoreCase))
        {
            return (DriverEvidence.OtherAdapter, null);
        }

        var evidence = new DriftEvidence(then, now);
        return (evidence.DriverChanged ? DriverEvidence.Changed : DriverEvidence.Unchanged, evidence);
    }

    /// <summary>The kind of evidence a caller-given pair is.</summary>
    internal DriverEvidence Kind => DriverChanged ? DriverEvidence.Changed
        : DriverAtChange is { Length: > 0 } && DriverNow is { Length: > 0 } ? DriverEvidence.Unchanged
        : DriverAtChange is { Length: > 0 } ? DriverEvidence.Unread
        : DriverEvidence.NotRecorded;
}

/// <summary>One recorded change and where it stands now.</summary>
/// <param name="Live">The value read now in the record's own words (a state word, a token value), or <c>null</c> when it couldn't be read.</param>
/// <param name="English">The finding in English, for the command line, the log and tests; the window words <see cref="State"/> and <see cref="Conditions"/> itself.</param>
/// <param name="Driver">What is known about the driver between the change and now (1.0 F0): shown beside a return to the old value, so "can't be told" and "not a driver update" differ.</param>
/// <param name="Evidence">The two driver versions, when <see cref="Driver"/> compared them.</param>
public sealed record ChangeDrift(string OperationId, RecordedChange Change, DriftState State, string? Live, IReadOnlyList<DriftCondition> Conditions, string English,
    DriverEvidence Driver = DriverEvidence.NotApplicable, DriftEvidence? Evidence = null)
{
    public const string ConditionSingleDisplay = "single-display";
    public const string ConditionOnGamingGpu = "display-on-gaming-gpu";
    public const string ConditionVrrActive = "vrr-active";
    public const string ConditionHighestRefresh = "highest-refresh";
    public const string ConditionLimitMatches = "limit-matches-refresh";

    /// <summary>The conditions that are read and don't hold now.</summary>
    public IEnumerable<DriftCondition> Broken => Conditions.Where(c => c.Holds == false);

    /// <summary>The conditions that couldn't be read now.</summary>
    public IEnumerable<DriftCondition> Unread => Conditions.Where(c => c.Holds is null);
}

/// <summary>
/// 1.0 F0 (F0-01): reads where each GPU setting and Windows graphics token Mesura changed stands now, from its record and a fresh reading, and says it in the states of
/// <see cref="DriftState"/>. It only reads: nothing here writes, and no state leads to a write by itself; putting a value back is Undo (which keeps its own "changed since" protection)
/// and setting it again is a new, ordinary apply. A record this model can't make sense of (an older version's, an edited one) reads <see cref="DriftState.Unknown"/>, never an exception.
/// </summary>
public static class ChangeDriftModel
{
    /// <summary>Whether a run has changes this model reads in detail (GPU settings and Windows graphics tokens Mesura made, not an undo of them).</summary>
    public static bool HasDriftableChanges(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return !IsUndo(run) && run.WindowsSteps.Any(s => s.Changes.Any(Driftable));
    }

    /// <summary>
    /// Where each GPU setting and graphics token a run changed stands now, newest last as recorded. An undo run has none (what it put back is the PC's own state again). An empty list means the
    /// run made no such change: there is no Mesura change to compare with.
    /// </summary>
    /// <param name="reader">A reader for this check (an evaluation pass is enough: nothing is written).</param>
    /// <param name="catalog">The catalog the conditions of a coordinated set are taken from; without one, conditions aren't read.</param>
    public static IReadOnlyList<ChangeDrift> ForRun(SetupRun run, ISystemReader reader, WindowsCatalog? catalog, DriftEvidence? evidence = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(reader);
        if (IsUndo(run))
        {
            return [];
        }

        var drifts = new List<ChangeDrift>();
        foreach (var step in run.WindowsSteps)
        {
            foreach (var change in step.Changes.Where(Driftable))
            {
                drifts.Add(Of(step.OperationId, change, reader, catalog, evidence));
            }
        }

        return drifts;
    }

    /// <summary>Where one recorded change stands now. Never throws for a record it can't make sense of: that reads <see cref="DriftState.Unknown"/>.</summary>
    public static ChangeDrift Of(string operationId, RecordedChange change, ISystemReader reader, WindowsCatalog? catalog, DriftEvidence? evidence = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            return change.Kind switch
            {
                ChangeKind.GpuFeature => Gpu(operationId ?? "", change, reader, catalog, evidence),
                ChangeKind.RegistryToken => Token(operationId ?? "", change, reader),
                _ => new(operationId ?? "", change, DriftState.Unknown, null, [], $"{change.Target}: this kind of change isn't read in detail here."),
            };
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException)
        {
            return new(operationId ?? "", change, DriftState.Unknown, null, [], $"{change.Target}: the record can't be compared with the PC ({e.Message}).");
        }
    }

    private static bool IsUndo(SetupRun run) => run.Operation is "windows-revert" or "undo";

    private static bool Driftable(RecordedChange change) => change.Kind is ChangeKind.GpuFeature or ChangeKind.RegistryToken;

    private static ChangeDrift Gpu(string operationId, RecordedChange change, ISystemReader reader, WindowsCatalog? catalog, DriftEvidence? given)
    {
        var driver = given?.Kind ?? DriverEvidence.NotRecorded;
        var evidence = given;
        ChangeDrift Make(DriftState state, string? live, string english, IReadOnlyList<DriftCondition>? conditions = null) =>
            new(operationId, change, state, live, conditions ?? [], $"{change.Target}: {english}", driver, evidence);

        var parts = (change.Name ?? "").Split(' ', 2);
        if (parts.Length != 2)
        {
            return Make(DriftState.Unknown, null, "the record names no GPU setting Mesura reads.");
        }

        var reading = reader.ReadGpuFeature(parts[0], parts[1]);
        if (reading is null)
        {
            return Make(DriftState.Unknown, null, "the record names a GPU setting Mesura doesn't read.");
        }

        if (given is null)
        {
            (driver, evidence) = DriftEvidence.For(change, reading);
        }

        switch (reading.Availability)
        {
            case GpuAvailability.Unreadable:
                return Make(DriftState.Unreadable, null, $"couldn't be read now{Because(reading.Note)}; nothing is assumed about it.");
            case GpuAvailability.NoAdapter:
                return Make(DriftState.NoLongerApplicable, null, $"this PC has no {parts[0].ToUpperInvariant()} graphics adapter now.");
            case GpuAvailability.NoDriver:
                return Make(DriftState.NoLongerSupported, null, $"the {parts[0].ToUpperInvariant()} driver's interface for it isn't there now{Because(reading.Note)}.");
        }

        switch (reading.Target)
        {
            case GpuTarget.NotGaming:
                return Make(DriftState.NoLongerApplicable, null, $"games no longer run on {reading.GpuName ?? "the GPU it was set on"}{Because(reading.TargetNote)}.");
            case GpuTarget.Unknown:
                return Make(DriftState.Unreadable, null, $"which GPU games run on couldn't be established now{Because(reading.TargetNote)}; nothing is assumed.");
        }

        if (reading.ReasonCode is { } code)
        {
            return Make(DriftState.NoLongerApplicable, null, $"{reading.Note ?? code}.");
        }

        if (reading.Supported is false)
        {
            return Make(DriftState.NoLongerSupported, null, $"the driver says {reading.GpuName ?? "this GPU"} doesn't offer it now.");
        }

        var live = reading.State ?? (reading.Enabled is { } on ? (on ? "on" : "off") : null);
        if (live is null)
        {
            return Make(DriftState.Unreadable, null, $"the driver gave no value for it now{Because(reading.Note)}; nothing is assumed about it.");
        }

        var conditions = Conditions(operationId, change, parts, reader, catalog);
        if (Same(live, change.After))
        {
            var broken = conditions.Where(c => c.Holds == false).Select(c => c.Code).ToList();
            return broken.Count > 0
                ? Make(DriftState.ConditionsChanged, live, $"holds what Mesura set ({WindowsEvaluator.GpuStateWords(live)}), and what it was set for no longer holds: {string.Join(", ", broken)}. Nothing is changed on its own; undo it or plan again.", conditions)
                : Make(DriftState.AsSet, live, $"holds what Mesura set ({WindowsEvaluator.GpuStateWords(live)})" + (conditions.Any(c => c.Holds is null) ? "; some of the conditions it was set for couldn't be read now." : "."), conditions);
        }

        if (change.PendingRestart && Same(live, change.Before))
        {
            return Make(DriftState.PendingRestart, live, $"Mesura's change ({WindowsEvaluator.GpuStateWords(change.After)}) waits for a restart; it still reads {WindowsEvaluator.GpuStateWords(live)}. If Windows has restarted since, the driver didn't apply it.", conditions);
        }

        if (change.LeftForUndo && Same(live, change.Before))
        {
            return Make(DriftState.LeftForUndo, live, $"Mesura stopped while writing it ({WindowsEvaluator.GpuStateWords(change.After)}); the switch reads {WindowsEvaluator.GpuStateWords(live)}, but the settings the driver changes beside it may still differ. Undo reads them all in a new session and puts back what differs; if it was undone since, nothing is left.", conditions);
        }

        if (Same(live, change.Before))
        {
            // A return to the old value proves a mismatch, not its cause. Only a driver version that changed on the same adapter makes a reset likely, and even then it is said as likely.
            return driver == DriverEvidence.Changed
                ? Make(DriftState.LikelyReset, live, $"is back to its value from before Mesura's change ({WindowsEvaluator.GpuStateWords(live)}), and the driver changed since ({evidence!.DriverAtChange} → {evidence.DriverNow}): likely reset by the driver update, though that isn't certain.", conditions)
                : Make(DriftState.BackToBefore, live, $"is back to its value from before Mesura's change ({WindowsEvaluator.GpuStateWords(live)}); {BackCause(driver, evidence)}", conditions);
        }

        return Make(DriftState.ChangedExternally, live, $"was changed since: Mesura set {WindowsEvaluator.GpuStateWords(change.After)}, it is {WindowsEvaluator.GpuStateWords(live)} now"
            + (driver == DriverEvidence.Changed ? $" (the driver also changed since, {evidence!.DriverAtChange} → {evidence.DriverNow}, which doesn't explain a third value)." : "."), conditions);
    }

    private static string BackCause(DriverEvidence driver, DriftEvidence? evidence) => driver switch
    {
        DriverEvidence.Unchanged => $"the driver is the same version as then ({evidence!.DriverNow}), so it wasn't a driver update; what put it back can't be told.",
        DriverEvidence.OtherAdapter => "the graphics adapter isn't the one the change was made on, so driver versions aren't compared; what put it back can't be told.",
        DriverEvidence.Unread => "the driver version can't be read now; what put it back (a driver reset, an update or a change by hand) can't be told.",
        _ => "the change didn't record the driver version; what put it back (a driver reset, an update or a change by hand) can't be told.",
    };

    /// <summary>
    /// The conditions a coordinated set was written under (policy 11), read now: the operation's own display requirements, and for a limit worked out from the refresh rate, whether the
    /// value Mesura wrote is still the one the refresh rate now gives.
    /// </summary>
    private static IReadOnlyList<DriftCondition> Conditions(string operationId, RecordedChange change, string[] parts, ISystemReader reader, WindowsCatalog? catalog)
    {
        var op = catalog?.ById(operationId) ?? WindowsCatalog.WithheldById(operationId);
        if (op is null)
        {
            return [];
        }

        var conditions = new List<DriftCondition>();
        foreach (var need in op.Requirements)
        {
            var code = need switch
            {
                DeviceRequirement.SingleDisplay => ChangeDrift.ConditionSingleDisplay,
                DeviceRequirement.DisplayOnGamingGpu => ChangeDrift.ConditionOnGamingGpu,
                DeviceRequirement.VrrActive or DeviceRequirement.AnyVrrActive => ChangeDrift.ConditionVrrActive,
                DeviceRequirement.RefreshAtMax => ChangeDrift.ConditionHighestRefresh,
                _ => null,
            };
            if (code is not null)
            {
                conditions.Add(new(code, WindowsEvaluator.RequirementHolds(need, reader)));
            }
        }

        var setting = op.GpuSettings.FirstOrDefault(g => g.Vendor.Equals(parts[0], StringComparison.OrdinalIgnoreCase) && g.Feature.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
        if (setting is { Computed: true })
        {
            var cap = reader.ReadDisplaySync() is { } facts ? DisplaySync.Assess(facts).Cap : null;
            conditions.Add(new(ChangeDrift.ConditionLimitMatches, cap is null ? null : Same(setting.DesiredState(cap), change.After)));
        }

        return conditions;
    }

    private static ChangeDrift Token(string operationId, RecordedChange change, ISystemReader reader)
    {
        // A Windows token has no driver: it is never "likely reset", and its driver evidence is not applicable.
        ChangeDrift Make(DriftState state, string? live, string english) => new(operationId, change, state, live, [], $"{change.Target}: {english}", DriverEvidence.NotApplicable);

        if (change.Hive is null || change.Path is null || change.Name is null || change.Token is null)
        {
            return Make(DriftState.Unknown, null, "the record names no token.");
        }

        var reading = reader.ReadRegistry(change.Hive, change.Path, change.Name);
        if (reading.Unreadable)
        {
            return Make(DriftState.Unreadable, null, "the value couldn't be read now; nothing is assumed about it.");
        }

        var tokens = !reading.ValueExists ? TokenString.TryParse(null, out _)
            : reading.Kind == RegistryKind.String ? TokenString.TryParse(reading.Value, out _)
            : null;
        if (tokens is null)
        {
            return Make(DriftState.Unreadable, null, "the value is in a form Mesura doesn't understand now, so it isn't interpreted.");
        }

        var live = tokens.Get(change.Token);
        var shown = live ?? "no entry";
        if (string.Equals(live, change.TokenAfter, StringComparison.Ordinal))
        {
            return Make(DriftState.AsSet, live, $"holds what Mesura set ({shown}).");
        }

        if (string.Equals(live, change.TokenBefore, StringComparison.Ordinal))
        {
            return Make(DriftState.BackToBefore, live, $"is back to its value from before Mesura's change ({shown}); what put it back can't be told.");
        }

        return Make(DriftState.ChangedExternally, live, $"was changed since: Mesura set {change.TokenAfter ?? "no entry"}, it is {shown} now.");
    }

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Because(string? note) => note is { Length: > 0 } ? $" ({note.TrimEnd('.')})" : string.Empty;
}

/// <summary>
/// 1.0 F0 (F0-01): the one mapping from a drift to its words, used by the window (localization keys) and the command line (state and English), so Activity and <c>mesura history show</c>
/// always name the same state. A cause is worded only where <see cref="ChangeDrift.Driver"/> gives evidence for it; a mismatch alone is never given a cause.
/// </summary>
public static class ChangeDriftWords
{
    /// <summary>The window's key for the state, and its arguments (for a likely reset, the two driver versions). A changed condition's names are added by the caller.</summary>
    public static (string Key, IReadOnlyList<string> Args) State(ChangeDrift drift)
    {
        ArgumentNullException.ThrowIfNull(drift);
        return drift.State == DriftState.LikelyReset
            ? ("Drift.LikelyReset", [drift.Evidence?.DriverAtChange ?? "?", drift.Evidence?.DriverNow ?? "?"])
            : ($"Drift.{drift.State}", []);
    }

    /// <summary>
    /// The window's key for what is known about the driver, shown beside a return to the old value only (where it decides between "can't be told" and "not a driver update"); otherwise
    /// <c>null</c>.
    /// </summary>
    public static (string Key, IReadOnlyList<string> Args)? Driver(ChangeDrift drift)
    {
        ArgumentNullException.ThrowIfNull(drift);
        if (drift.State != DriftState.BackToBefore)
        {
            return null;
        }

        return drift.Driver switch
        {
            DriverEvidence.Unchanged => ("Drift.Driver.Unchanged", [drift.Evidence?.DriverNow ?? "?"]),
            DriverEvidence.Unread => ("Drift.Driver.Unread", []),
            DriverEvidence.OtherAdapter => ("Drift.Driver.OtherAdapter", []),
            DriverEvidence.NotRecorded => ("Drift.Driver.NotRecorded", []),
            _ => null,
        };
    }

    /// <summary>The command line's line for a drift (<c>mesura history show</c>): the state's name, then the finding in English.</summary>
    public static string CommandLine(ChangeDrift drift)
    {
        ArgumentNullException.ThrowIfNull(drift);
        return $"  [{drift.State}] {drift.English}";
    }
}
