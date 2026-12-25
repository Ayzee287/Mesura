namespace Mesura.Core.Windows;

/// <summary>
/// Makes the changes an operation needs. The one implementation (<c>WindowsWriter</c> in the setup component) owns
/// the registry writes and the <c>dism</c>/<c>powercfg</c> launches; failures are thrown, and the configurator turns
/// them into an outcome.
/// </summary>
public interface IWindowsWriter
{
    /// <summary>
    /// 1.0 F0 (F0-03): takes the machine-wide write lock for one transaction (an apply or an undo, journal and record included), shared by the window and the command line. A lease that isn't
    /// <see cref="IWriteLease.Acquired"/> means another Mesura change is running: nothing may be written. A writer without such a lock (tests, models) grants every transaction.
    /// </summary>
    IWriteLease BeginWrites(string purpose) => WriteLease.Unlocked;

    void SetRegistry(string hive, string path, string name, RegistryKind kind, string value);

    void DeleteRegistry(string hive, string path, string name);

    /// <summary>Sets a REG_EXPAND_SZ value (a path that may hold <c>%SystemRoot%</c>); only the cursor bonus needs it, the catalog writes plain strings.</summary>
    void SetRegistryExpandString(string hive, string path, string name, string value) =>
        throw new NotSupportedException("This writer can't set an expandable string.");

    /// <summary>Removes a key if it holds no values and no subkeys; does nothing otherwise.</summary>
    void DeleteRegistryKeyIfEmpty(string hive, string path);

    /// <summary>
    /// Replaces a string value only while it still holds <paramref name="expected"/> (<c>null</c>: there is no value), in one step: the token primitive's write (1.0 P5), so a change
    /// another program made since Mesura read the value is never overwritten. <paramref name="replacement"/> <c>null</c> deletes the value. Throws
    /// <see cref="InvalidOperationException"/>, writing nothing, when the value no longer holds <paramref name="expected"/>. Only the Windows graphics settings string
    /// (<see cref="RegistryTokenSetting.IsLocation"/>) is written this way.
    /// </summary>
    void ReplaceRegistryString(string hive, string path, string name, string? expected, string? replacement) =>
        throw new NotSupportedException("This writer can't replace a token string.");

    void SetServiceStart(string name, int start);

    /// <summary>Turns an optional feature on or off; returns whether a restart is needed to finish.</summary>
    bool SetFeature(string name, bool enabled);

    /// <summary>Installs a power scheme from a built-in template, keeping the template's GUID.</summary>
    void CreatePowerScheme(string schemeGuid);

    void ActivatePowerScheme(string schemeGuid);

    /// <summary>
    /// Copies a built-in power scheme to a new scheme with its own GUID, name and description (a Mesura plan). The copy is not made
    /// active; nothing about the source changes.
    /// </summary>
    void DuplicatePowerScheme(string sourceGuid, string newGuid, string name, string description) =>
        throw new NotSupportedException("This writer can't copy a power scheme.");

    /// <summary>Sets one advanced property of one adapter (by its interface GUID) to a registry value the driver lists; the adapter restarts and the call returns when it is up again.</summary>
    void SetAdapterProperty(string interfaceGuid, string keyword, string registryValue) =>
        throw new NotSupportedException("This writer can't set an adapter property.");

    /// <summary>Turns one protocol binding of one adapter on or off.</summary>
    void SetAdapterBinding(string interfaceGuid, string componentId, bool enabled) =>
        throw new NotSupportedException("This writer can't change an adapter binding.");

    /// <summary>Sets whether Windows may turn one adapter off to save power.</summary>
    void SetAdapterPower(string interfaceGuid, bool allowTurnOff) =>
        throw new NotSupportedException("This writer can't change an adapter's power management.");

    /// <summary>Sets one value of one scheme (AC or battery), whether or not the scheme is active; nothing is re-applied.</summary>
    void SetSchemeValue(string scheme, string subgroup, string setting, uint value, bool dc) =>
        throw new NotSupportedException("This writer can't set a value of a power scheme.");

    /// <summary>Deletes a power scheme this product installed (never the active one).</summary>
    void DeletePowerScheme(string schemeGuid);

    /// <summary>Sets a power setting's AC value in a scheme and reapplies the scheme if it is active.</summary>
    void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue);

    /// <summary>Turns one of Windows' own scheduled tasks on or off (the task itself is kept).</summary>
    void SetTaskEnabled(string path, bool enabled);

    /// <summary>Sets one global TCP/IP setting (<see cref="TcpGlobalSetting"/>: an allowed netsh name and value only).</summary>
    void SetTcpGlobal(string name, string value);

    /// <summary>Changes one <see cref="SystemSetting"/> through its Windows tool (an allowed kind, name and value only).</summary>
    void SetSystemSetting(string kind, string name, string value) =>
        throw new NotSupportedException($"This writer can't change {kind} {name}.");

    /// <summary>
    /// Turns one GPU driver switch on or off through the maker's own interface (1.0 P2: journal-first). The engine has already made <paramref name="changeId"/> and kept it in the run's journal;
    /// the writer keeps its own record under that same id before the driver is touched, writes, has the result read by an independent session and throws unless the requested state is confirmed.
    /// A failure is a <see cref="GpuWriteException"/> that says whether anything it changed remains. On success it returns <paramref name="changeId"/>, which <see cref="UndoGpuChange"/> needs.
    /// </summary>
    GpuWriteResult SetGpuFeature(string vendor, string feature, int gpuIndex, bool enabled, string changeId) =>
        throw new NotSupportedException("This writer can't change a GPU switch.");

    /// <summary>
    /// 1.0 P6: writes one GPU setting with a value through its maker's writer (NVIDIA's Base Profile writer of P3, AMD's writer of P4) under the engine's <paramref name="changeId"/>, with the same
    /// contract as <see cref="SetGpuFeature"/>: record first, write, independent read-back, a <see cref="GpuWriteException"/> saying whether anything remains when it doesn't end applied.
    /// </summary>
    GpuWriteResult SetGpuValue(GpuWriteRequest request, string changeId) =>
        throw new NotSupportedException("This writer can't change a GPU setting.");

    /// <summary>
    /// 1.0 P7: writes NVIDIA's variable-refresh set (the frame limit at the cap and/or V-Sync on) as one transaction: one DRS session, one save, each half recorded under its own id first, both read
    /// back, both put back unless both are in place. Throws a <see cref="GpuWriteException"/> saying whether anything remains.
    /// </summary>
    void SetGpuSet(IReadOnlyList<(GpuWriteRequest Request, string ChangeId)> items) =>
        throw new NotSupportedException("This writer can't write a set of GPU settings.");

    /// <summary>Puts back a GPU change from its record: the switch and what the driver changed beside it; throws unless a new reading shows the state from before.</summary>
    void UndoGpuChange(string changeId) =>
        throw new NotSupportedException("This writer can't undo a GPU change.");

    /// <summary>
    /// 1.0 F3 (F3-05): whether the maker's writer still holds this change open for undo: <c>false</c> when its record says the change is already put back or was never written (Reverted,
    /// NotWritten), <c>true</c> for any other status, <c>null</c> when it can't tell (no record, an unreadable one, a writer that keeps none). Only read, never written; used for a change kept
    /// <see cref="RecordedChange.LeftForUndo"/>, whose switch reads as before either way, so a second Undo after a confirmed one has nothing to do.
    /// </summary>
    bool? GpuChangeOpen(string changeId) => null;

    /// <summary>Removes one packaged app for the signed-in user, by its full package name.</summary>
    void RemoveAppx(string packageFullName) =>
        throw new NotSupportedException("This writer can't remove apps.");

    /// <summary>Registers a removed app again from Windows' staged copy, by its package family name.</summary>
    void RestoreAppx(string packageFamilyName) =>
        throw new NotSupportedException("This writer can't restore apps.");
}

/// <summary>
/// Applies and reverts catalog operations: inspect, skip what is inapplicable or already done, change only the settings
/// that differ, read each one back, and record its exact before-image. An operation is all-or-nothing: if one of its
/// settings fails, the ones already changed are put back. Reverting restores before-images only where the setting still
/// holds the value the run wrote, so a later choice the user made is never overwritten.
/// </summary>
public sealed class WindowsConfigurator
{
    private readonly ISystemReader _reader;
    private readonly IWindowsWriter _writer;
    private readonly WindowsCatalog? _trusted;

    /// <summary>The sentence of an operation refused because it uses a writer this build holds back (<see cref="WindowsCatalog.HeldBackWriter"/>).</summary>
    public const string HeldBackDetail =
        "Not applied: held back in this build until its write is validated on real hardware; nothing was changed. A run that changed it can still be undone.";

    /// <summary>
    /// The hold-back check before every write (<see cref="WindowsCatalog.HeldBackWriter"/>). Only the engine tests, which drive the held-back writers against stand-ins, replace it;
    /// product code can't (internal).
    /// </summary>
    internal Func<WindowsOperation, string?> HeldBackWriterCheck { get; init; } = WindowsCatalog.HeldBackWriter;

    /// <param name="trustedCatalog">
    /// When given, an undo only restores targets that the recorded operation declares in this catalog (<see cref="RevertTrust"/>): a history
    /// record is a user-writable file and must not be able to point an elevated undo at a registry value, service or task the operation
    /// never touches. The app and the command line always pass it; tests with synthetic records leave it out.
    /// </param>
    public WindowsConfigurator(ISystemReader reader, IWindowsWriter writer, WindowsCatalog? trustedCatalog = null)
    {
        _trusted = trustedCatalog;
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        if (reader is IEvaluationPass)
        {
            // 1.0 F0 (F0-02): every check that authorises a write reads afresh; a pass's snapshot is for previews and plans only.
            throw new ArgumentException("The engine reads the PC afresh for every write; an evaluation pass reader can't be used for one.", nameof(reader));
        }

        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    public IReadOnlyList<OperationEvaluation> Preview(IEnumerable<WindowsOperation> operations)
    {
        // 1.0 F0 (F0-02): one pass, so each GPU driver's report is read once for the whole preview; a write never uses it (ApplyOne reads again).
        var pass = _reader.ForEvaluationPass();
        return [.. operations.DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase).Select(o => WindowsEvaluator.Evaluate(o, pass))];
    }

    /// <summary>1.0 F0 (F0-03): every operation of a batch refused because another Mesura change holds the write lock; nothing was read for a write, journaled or written.</summary>
    public static IReadOnlyList<WindowsOpOutcome> Busy(IEnumerable<WindowsOperation> operations, IWriteLease lease)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(lease);
        return [.. operations.DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase)
            .Select(op => new WindowsOpOutcome(op.Id, op.Name, WindowsOpStatus.Failed, WriteLease.BusyDetail(lease), op.Activation, []))];
    }

    /// <summary>
    /// Applies operations, keeping each change's before-image in <paramref name="journal"/> before the change is made (0.8), so a run that never ends
    /// (a crash, a power cut, a killed process) can still be found and undone. The only overload production code may call.
    /// </summary>
    public IReadOnlyList<WindowsOpOutcome> Apply(IEnumerable<WindowsOperation> operations, CancellationToken cancellationToken, IChangeJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return ApplyCore(operations, cancellationToken, journal);
    }

    /// <summary>
    /// The same without a journal, for tests that check only the engine's logic. <b>Banned in production code</b> (<c>BannedSymbols.txt</c>, RS0030): a
    /// run that changes a real PC must pass its journal.
    /// </summary>
    public IReadOnlyList<WindowsOpOutcome> Apply(IEnumerable<WindowsOperation> operations, CancellationToken cancellationToken = default) =>
        ApplyCore(operations, cancellationToken, null);

    private IReadOnlyList<WindowsOpOutcome> ApplyCore(IEnumerable<WindowsOperation> operations, CancellationToken cancellationToken, IChangeJournal? journal)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var outcomes = new List<WindowsOpOutcome>();
        var batch = operations.DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase).ToList();

        // 1.0 F0 (F0-03): one transaction at a time on this PC, whichever Mesura process runs it. Refused before anything is read for the write or journaled: nothing is changed.
        using var lease = _writer.BeginWrites("apply");
        if (!lease.Acquired)
        {
            return Busy(batch, lease);
        }

        var conflicts = ConflictsById(ActingHere(batch, _reader.ForEvaluationPass()));
        // Power settings are written into whichever plan is active, so a plan switch in the same batch goes first;
        // otherwise the order given is kept (the sort is stable).
        foreach (var op in batch.OrderBy(o => o.PowerPlan is null ? 1 : 0))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            // Two operations that set the same thing differently would leave whichever ran last, both reported as
            // applied: neither runs, and the user picks one.
            // 1.0.0 Stable (OD-5): a held-back writer is refused here, whichever catalog, level, saved setup or caller named the operation; nothing is read for it or journaled.
            outcomes.Add(HeldBackWriterCheck(op) is not null
                ? new WindowsOpOutcome(op.Id, op.Name, WindowsOpStatus.Failed, HeldBackDetail, op.Activation, [])
                : conflicts.TryGetValue(op.Id, out var why)
                ? new WindowsOpOutcome(op.Id, op.Name, WindowsOpStatus.Failed, "Not applied: " + why, op.Activation, [])
                : ApplyOne(op, journal));
        }

        return outcomes;
    }

    /// <summary>
    /// Pairs of operations in one selection that set the same setting to different values (for example taskbar search
    /// as an icon and hidden, or two power plans), each as a sentence naming both and the setting. Empty when they can
    /// run together. With a reader, only operations that can act on this PC count (one that doesn't apply here, is
    /// guided or manual, or can't be read changes nothing, so it conflicts with nothing).
    /// </summary>
    public static IReadOnlyList<string> Conflicts(IEnumerable<WindowsOperation> operations, ISystemReader? reader = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var batch = operations.DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return [.. ConflictsById(reader is null ? batch : ActingHere(batch, reader.ForEvaluationPass())).Values.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The same conflicts as <see cref="Conflicts"/>, as groups of operations (each group sets one setting differently),
    /// so an interface can name them in its own language. Each group is listed once.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<WindowsOperation>> ConflictGroups(IEnumerable<WindowsOperation> operations, ISystemReader? reader = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var batch = operations.DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var acting = reader is null ? batch : ActingHere(batch, reader.ForEvaluationPass());
        var groups = new List<IReadOnlyList<WindowsOperation>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in ConflictingWrites(acting))
        {
            var key = string.Join("|", group.Select(o => o.Id).Order(StringComparer.OrdinalIgnoreCase));
            if (seen.Add(key))
            {
                groups.Add(group);
            }
        }

        return groups;
    }

    private static List<WindowsOperation> ActingHere(IEnumerable<WindowsOperation> operations, ISystemReader reader) =>
        [.. operations.Where(o => WindowsEvaluator.Evaluate(o, reader).State is OperationState.Applied or OperationState.NotApplied or OperationState.Partial)];

    /// <summary>
    /// One write to a setting, as the conflict check compares it: a whole value, or (registry bit fields) only some bits set or cleared, every other bit
    /// kept as found (<see cref="RegistrySetting.SetBits"/>, <see cref="RegistrySetting.ClearBits"/>).
    /// </summary>
    private sealed record Write(string Value, uint SetBits = 0, uint ClearBits = 0, string? Token = null)
    {
        public bool Masked => SetBits != 0 || ClearBits != 0;
    }

    private static IEnumerable<(string Target, Write Write)> Targets(WindowsOperation op) =>
        op.Registry.Concat(op.RegistryEachSettings.Select(e => new RegistrySetting(e.Hive, e.PathPattern, e.Name, e.Kind, e.Value)))
            .Select(r => ($@"{r.Hive}\{r.Path}\{r.Name}".ToUpperInvariant(), new Write(r.Value, r.SetBits, r.ClearBits)))
            .Concat(op.RegistryTokens.Select(t => ($@"{t.Hive}\{t.Path}\{t.Name}".ToUpperInvariant(), new Write(t.Value, Token: t.Key))))
            .Concat(op.Services.Select(s => ($"SERVICE {s.Name}".ToUpperInvariant(), new Write(s.Start.ToString()))))
            .Concat(op.Features.Select(f => ($"FEATURE {f.Name}".ToUpperInvariant(), new Write(f.Enabled.ToString()))))
            .Concat(op.Tasks.Select(t => ($"TASK {t.Path}".ToUpperInvariant(), new Write(t.Enabled.ToString()))))
            .Concat(op.PowerSettings.Select(p => ($"POWER {p.Subgroup} {p.Setting}".ToUpperInvariant(), new Write(p.AcValue.ToString(System.Globalization.CultureInfo.InvariantCulture)))))
            .Concat(op.TcpSettings.Select(t => ($"TCP {t.Name}".ToUpperInvariant(), new Write(t.Value))))
            .Concat(op.SystemSettings.Select(t => ($"SYSTEM {t.Kind} {t.Name}".ToUpperInvariant(), new Write(t.Value))))
            .Concat(op.AppxSettings.Select(a => ($"APPX {a.Name}".ToUpperInvariant(), new Write("removed"))))
            .Concat(op.PowerPlan is { } plan ? [("ACTIVE POWER SCHEME", new Write(plan.SchemeGuid))] : []);

    /// <summary>
    /// Whether two writes to one setting disagree (0.9 compares bit fields by their bits, not as text). Two whole values disagree when they differ. Two
    /// masked writes disagree only when one sets a bit the other clears; setting or clearing different bits of one value, or the same bit the same way, is
    /// no conflict. A whole value disagrees with a masked write when it doesn't have the bits the mask sets, or has bits it clears; a whole value that isn't
    /// a number can't be compared by bits and counts as a conflict.
    /// </summary>
    private static bool Disagree(Write a, Write b)
    {
        // 1.0 P5: two token writes to one string disagree only on the same token with different values; a write of the whole string (or of bits of it) replaces every token.
        if (a.Token is not null || b.Token is not null)
        {
            return a.Token is null || b.Token is null
                || (string.Equals(a.Token, b.Token, StringComparison.OrdinalIgnoreCase) && !string.Equals(a.Value, b.Value, StringComparison.Ordinal));
        }

        if (!a.Masked && !b.Masked)
        {
            return !string.Equals(a.Value, b.Value, StringComparison.OrdinalIgnoreCase);
        }

        if (a.Masked && b.Masked)
        {
            return (a.SetBits & b.ClearBits) != 0 || (a.ClearBits & b.SetBits) != 0;
        }

        var (whole, masked) = a.Masked ? (b, a) : (a, b);
        return Number(whole.Value) is not { } value || (value & masked.SetBits) != masked.SetBits || (value & masked.ClearBits) != 0;
    }

    private static uint? Number(string value) =>
        uint.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n
        : value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex) ? hex
        : int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var signed) ? unchecked((uint)signed)
        : null;

    /// <summary>Each setting written differently by two or more of the operations: the setting and the operations.</summary>
    private static IEnumerable<IReadOnlyList<WindowsOperation>> ConflictingWrites(IReadOnlyList<WindowsOperation> operations) =>
        ConflictingTargets(operations).Select(c => c.Operations);

    private static IEnumerable<(string Target, IReadOnlyList<WindowsOperation> Operations)> ConflictingTargets(IReadOnlyList<WindowsOperation> operations)
    {
        var writes = operations.SelectMany(op => Targets(op).Select(t => (Op: op, t.Target, t.Write))).ToList();
        foreach (var group in writes.GroupBy(w => w.Target))
        {
            var list = group.ToList();
            var involved = new List<WindowsOperation>();
            for (var i = 0; i < list.Count; i++)
            {
                for (var j = i + 1; j < list.Count; j++)
                {
                    if (!list[i].Op.Id.Equals(list[j].Op.Id, StringComparison.OrdinalIgnoreCase) && Disagree(list[i].Write, list[j].Write))
                    {
                        involved.Add(list[i].Op);
                        involved.Add(list[j].Op);
                    }
                }
            }

            if (involved.Count > 0)
            {
                yield return (group.Key, [.. involved.DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase)]);
            }
        }
    }

    private static Dictionary<string, string> ConflictsById(IReadOnlyList<WindowsOperation> operations)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (target, ops) in ConflictingTargets(operations))
        {
            var names = string.Join(" and ", ops.Select(o => $"'{o.Id}'"));
            var setting = ops[0].Registry.FirstOrDefault(r => $@"{r.Hive}\{r.Path}\{r.Name}".Equals(target, StringComparison.OrdinalIgnoreCase))?.Target
                ?? target.ToLowerInvariant();
            foreach (var op in ops)
            {
                result.TryAdd(op.Id, $"{names} set {setting} to different values; choose one of them.");
            }
        }

        return result;
    }

    private WindowsOpOutcome ApplyOne(WindowsOperation op, IChangeJournal? journal)
    {
        WindowsOpOutcome Outcome(WindowsOpStatus status, string detail, IReadOnlyList<RecordedChange>? changes = null) =>
            new(op.Id, op.Name, status, detail, op.Activation, changes ?? []);

        // 1.0 F0 (F0-02): read at the moment of the write, in a pass of its own, so the operation's conditions are judged on one reading; never a reading kept from the plan.
        var evaluation = WindowsEvaluator.Evaluate(op, _reader.ForEvaluationPass());
        switch (evaluation.State)
        {
            case OperationState.Manual:
                return Outcome(WindowsOpStatus.Manual, "A procedure carried out by hand; nothing was changed.");
            case OperationState.Observation:
                return Outcome(WindowsOpStatus.Observation, evaluation.Reason);
            case OperationState.Inapplicable:
                return Outcome(WindowsOpStatus.Inapplicable, evaluation.Reason);
            case OperationState.Unknown:
                return Outcome(WindowsOpStatus.Unknown, evaluation.Reason);
            case OperationState.PendingRestart:
                // Nothing to write, and nothing to claim: the value is stored but Windows hasn't put it in effect.
                return new WindowsOpOutcome(op.Id, op.Name, WindowsOpStatus.Applied, evaluation.Reason, op.Activation == Activation.Immediate ? Activation.Reboot : op.Activation, []);
            case OperationState.Blocked:
                return Outcome(WindowsOpStatus.Blocked, evaluation.Reason);
            case OperationState.Applied:
                return Outcome(WindowsOpStatus.AlreadyApplied, evaluation.Reason);
        }

        if (op.NeedsElevation && !_reader.IsElevated)
        {
            return Outcome(WindowsOpStatus.NeedsElevation, "Changes machine-wide settings, which needs administrator rights; nothing was changed.");
        }

        var done = new ChangeList(journal, op);
        var restartNeeded = false;
        try
        {
            foreach (var setting in op.ResolveRegistry(_reader))
            {
                var before = _reader.ReadRegistry(setting.Hive, setting.Path, setting.Name);
                if (before.Unreadable)
                {
                    throw new InvalidOperationException($"{setting.Target} couldn't be read, so it has no before-image; left alone.");
                }

                if (WindowsEvaluator.IsMet(setting, before))
                {
                    continue;
                }

                if (before.ValueExists && before.Kind is null)
                {
                    throw new InvalidOperationException($"{setting.Target} exists with a value type Mesura doesn't write; left alone.");
                }

                var (kind, value) = WindowsEvaluator.ValueToWrite(setting, before)
                    ?? throw new InvalidOperationException($"{setting.Target} holds '{before.Value}', which isn't a number; left alone.");
                // Recorded before the write: if the write fails half-way, the undo below still puts the value back.
                done.Add(new RecordedChange(ChangeKind.Registry, setting.Target, setting.Hive, setting.Path, setting.Name,
                    before.ValueExists ? before.Kind : kind, before.ValueExists ? before.Value : null, value,
                    kind, KeyCreated: !before.KeyExists, UserSid: setting.Hive == "HKCU" ? _reader.User.Sid : null));
                _writer.SetRegistry(setting.Hive, setting.Path, setting.Name, kind, value);
                if (!WindowsEvaluator.Matches(_reader.ReadRegistry(setting.Hive, setting.Path, setting.Name), kind, value))
                {
                    throw new WindowsWriteException($"Windows didn't keep {setting.Target} (a policy or protection may own it).", WindowsFailure.NotKept);
                }
            }

            foreach (var token in op.RegistryTokens)
            {
                ApplyToken(token, done);
            }

            foreach (var service in op.Services)
            {
                var before = _reader.ReadService(service.Name);
                if (!before.Exists || before.Start == (int)service.Start)
                {
                    continue; // absent here (e.g. removed by the image) or already as wanted
                }

                done.Add(new RecordedChange(ChangeKind.Service, service.Target, null, null, service.Name, null,
                    before.Start?.ToString(System.Globalization.CultureInfo.InvariantCulture), ((int)service.Start).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                _writer.SetServiceStart(service.Name, (int)service.Start);
                if (_reader.ReadService(service.Name).Start != (int)service.Start)
                {
                    throw new WindowsWriteException($"Windows didn't keep the start type of {service.Name} (it may be protected).", WindowsFailure.NotKept);
                }
            }

            foreach (var feature in op.Features)
            {
                var before = _reader.ReadFeature(feature.Name);
                if (before is FeatureState.Absent || before == (feature.Enabled ? FeatureState.Enabled : FeatureState.Disabled))
                {
                    continue;
                }

                done.Add(new RecordedChange(ChangeKind.Feature, feature.Target, null, null, feature.Name, null,
                    before.ToString(), feature.Enabled ? nameof(FeatureState.Enabled) : nameof(FeatureState.Disabled)));
                restartNeeded |= _writer.SetFeature(feature.Name, feature.Enabled);
            }

            foreach (var task in op.Tasks)
            {
                var before = _reader.ReadTask(task.Path);
                var wanted = task.Enabled ? FeatureState.Enabled : FeatureState.Disabled;
                if (before is FeatureState.Absent || before == wanted)
                {
                    continue; // not on this PC (removed by the image), or already as wanted
                }

                if (before is FeatureState.Unknown)
                {
                    // Without its current state there is no before-image to restore, so nothing is changed.
                    throw new InvalidOperationException($"The state of {task.Path} couldn't be read.");
                }

                done.Add(new RecordedChange(ChangeKind.Task, task.Target, null, task.Path, null, null, before.ToString(), wanted.ToString()));
                _writer.SetTaskEnabled(task.Path, task.Enabled);
                if (_reader.ReadTask(task.Path) != wanted)
                {
                    throw new WindowsWriteException($"Windows didn't keep {task.Path} {(task.Enabled ? "on" : "off")}.", WindowsFailure.NotKept);
                }
            }

            foreach (var tcp in op.TcpSettings)
            {
                var before = _reader.ReadTcpGlobal(tcp.Name)
                    ?? throw new WindowsWriteException($"The TCP setting {tcp.Name} couldn't be read, so it has no before-image; left alone.", WindowsFailure.Unreadable);
                if (string.Equals(before, tcp.Value, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!TcpGlobalSetting.IsAllowed(tcp.Name, before))
                {
                    // A value netsh can't be given back (an unrecognised level) would make the change impossible to undo.
                    throw new WindowsWriteException($"The TCP setting {tcp.Name} reads '{before}', which Mesura can't restore; left alone.", WindowsFailure.Unreadable);
                }

                done.Add(new RecordedChange(ChangeKind.TcpGlobal, tcp.Target, null, null, tcp.Name, null, before.ToLowerInvariant(), tcp.Value.ToLowerInvariant()));
                _writer.SetTcpGlobal(tcp.Name, tcp.Value);
                if (!string.Equals(_reader.ReadTcpGlobal(tcp.Name), tcp.Value, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WindowsWriteException($"Windows didn't keep the TCP setting {tcp.Name} at {tcp.Value} (a policy or a TCP setting template may hold another value).", WindowsFailure.NotKept);
                }
            }

            foreach (var app in op.AppxSettings)
            {
                var installed = _reader.ReadAppxPackages(app.Name)
                    ?? throw new InvalidOperationException($"The installed apps couldn't be read, so {app.Name} has no before-image; left alone.");
                foreach (var fullName in installed)
                {
                    // The signed-in user it was removed for (0.9), so an undo for another user is refused rather than registering the app for them.
                    done.Add(new RecordedChange(ChangeKind.Appx, app.Target, null, fullName, app.Name, null, "installed", "removed", UserSid: _reader.User.Sid));
                    _writer.RemoveAppx(fullName);
                    if (_reader.ReadAppxPackages(app.Name) is not { } after || after.Contains(fullName, StringComparer.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Windows didn't remove {app.Name} (it may be a protected system app).");
                    }
                }
            }

            foreach (var system in op.SystemSettings)
            {
                var before = _reader.ReadSystemSetting(system.Kind, system.Name)
                    ?? throw new WindowsWriteException($"{system.Target} couldn't be read, so it has no before-image; left alone.", WindowsFailure.Unreadable);
                if (string.Equals(before, system.Value, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!SystemSetting.IsAllowed(system.Kind, system.Name, before))
                {
                    // A reading the tool can't be given back would make the change impossible to undo.
                    throw new WindowsWriteException($"{system.Target} reads '{before}', which Mesura can't restore; left alone.", WindowsFailure.Unreadable);
                }

                done.Add(new RecordedChange(ChangeKind.SystemSetting, system.Target, null, system.Kind, system.Name, null, before.ToLowerInvariant(), system.Value.ToLowerInvariant()));
                _writer.SetSystemSetting(system.Kind, system.Name, system.Value);
                if (!string.Equals(_reader.ReadSystemSetting(system.Kind, system.Name), system.Value, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WindowsWriteException($"Windows didn't keep {system.Target} at {system.Value}.", WindowsFailure.NotKept);
                }
            }

            if (op.AdapterSettings.Count > 0)
            {
                ApplyAdapters(op, done);
            }

            if (op.GpuSettings.Count > 0)
            {
                restartNeeded |= ApplyGpu(op, done);
            }

            if (op.PowerSettings.Count > 0)
            {
                var active = _reader.ReadPower().ActiveScheme
                    ?? throw new InvalidOperationException("The active power plan couldn't be read.");
                foreach (var setting in op.PowerSettings)
                {
                    var before = _reader.ReadPowerSetting(active, setting.Subgroup, setting.Setting);
                    if (before is null || before == setting.AcValue)
                    {
                        continue; // not on this machine, or already as wanted
                    }

                    done.Add(new RecordedChange(ChangeKind.PowerSetting, setting.Target, null, setting.Subgroup, setting.Setting, null,
                        before.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        setting.AcValue.ToString(System.Globalization.CultureInfo.InvariantCulture), Scheme: active));
                    _writer.SetPowerSetting(active, setting.Subgroup, setting.Setting, setting.AcValue);
                    if (_reader.ReadPowerSetting(active, setting.Subgroup, setting.Setting) != setting.AcValue)
                    {
                        throw new WindowsWriteException($"Windows didn't keep {setting.Name}.", WindowsFailure.NotKept);
                    }
                }
            }

            if (op.PowerPlan is { IsMesuraPlan: true } mesuraPlan)
            {
                restartNeeded |= ApplyMesuraPlan(mesuraPlan, done);
            }
            else if (op.PowerPlan is { } plan)
            {
                var power = ReadPowerPlans();
                if (!power.Schemes.Contains(plan.SchemeGuid))
                {
                    done.Add(new RecordedChange(ChangeKind.PowerSchemeCreated, $"power scheme {plan.Name}", null, null, null, null,
                        null, plan.SchemeGuid));
                    _writer.CreatePowerScheme(plan.SchemeGuid);
                }

                done.Add(new RecordedChange(ChangeKind.PowerScheme, plan.Target, null, null, null, null, power.ActiveScheme, plan.SchemeGuid));
                _writer.ActivatePowerScheme(plan.SchemeGuid);
                if (!string.Equals(_reader.ReadPower().ActiveScheme, plan.SchemeGuid, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WindowsWriteException($"Windows didn't make {plan.Name} active.", WindowsFailure.NotKept);
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException
            or System.Security.SecurityException or ArgumentException)
        {
            // A write that failed without taking effect leaves nothing to put back: its record is dropped, so the user isn't
            // told a change "couldn't be put back" that never happened. A feature is read from a cache and dism may still be
            // working, so its record is kept.
            if (done.Count > 0 && done[^1].Kind is not (ChangeKind.Feature or ChangeKind.GpuFeature) && AtBefore(done[^1]))
            {
                done.RemoveAt(done.Count - 1);
            }

            // Product quality, Phase 1 (MQ-06): each put-back is read again; one that doesn't read as before (or can't be read) is not called put back and stays in
            // the record, so Undo can retry it and nobody is told the PC is as it was when that isn't established.
            var (stuck, afterRestart) = Undo(done);
            var putBack = done.Count - stuck.Count - afterRestart;
            var note = done.Count == 0 ? ""
                : stuck.Count == 0 && afterRestart == 0 ? $" {Settings(putBack)} it had already changed {(putBack == 1 ? "was" : "were")} put back, and a new reading shows {(putBack == 1 ? "it" : "them")} as before."
                : stuck.Count == 0 ? $" What it had already changed was put back; {afterRestart} Windows feature(s) go back to their earlier state only after a restart, so that part can't be read back yet."
                : $" {stuck.Count} of {Settings(done.Count)} it had already changed couldn't be put back or don't read as before; {(stuck.Count == 1 ? "it is" : "they are")} kept in this record, so Undo can retry {(stuck.Count == 1 ? "it" : "them")}.";
            var failure = e switch
            {
                WindowsWriteException w => w.Failure,
                UnauthorizedAccessException or System.Security.SecurityException => WindowsFailure.AccessDenied,
                _ => null,
            };
            var message = e is WindowsWriteException written ? written.WithTechnical : e.Message;
            return new WindowsOpOutcome(op.Id, op.Name, WindowsOpStatus.Failed, message + note, op.Activation, stuck, failure);
        }

        var activation = restartNeeded ? Activation.Reboot : op.Activation;
        var detail = activation switch
        {
            Activation.ExplorerRestart => "Applied; visible after Explorer restarts or you sign out.",
            Activation.SignOut => "Applied; takes effect after you sign out and back in.",
            Activation.Reboot => "Applied; takes effect after Windows restarts.",
            _ => "Applied.",
        };
        return new WindowsOpOutcome(op.Id, op.Name, WindowsOpStatus.Applied, detail + AbsentNote(evaluation), activation, [.. done]);
    }

    /// <summary>
    /// An operation's changes so far, in order. Adding one first hands it to the run's journal, which must keep it before it returns: so every
    /// change is on disk before the write it describes, and a journal that can't keep it stops the change from being made (the operation fails and
    /// what it already changed is put back).
    /// </summary>
    private sealed class ChangeList(IChangeJournal? journal, WindowsOperation op) : System.Collections.ObjectModel.Collection<RecordedChange>
    {
        protected override void InsertItem(int index, RecordedChange item)
        {
            if (journal is not null)
            {
                Keep(journal, op.Id, op.Name, op.Activation, item);
            }

            base.InsertItem(index, item);
        }
    }

    /// <summary>Hands a change to the journal before it is made; a failure becomes an <see cref="IOException"/> the operation reports, never a silent write.</summary>
    private static void Keep(IChangeJournal journal, string operationId, string operationName, Activation activation, RecordedChange change)
    {
        try
        {
            journal.Record(operationId, operationName, activation, change);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ArgumentException)
        {
            throw new IOException($"Mesura couldn't save the undo information for {change.Target} before changing it ({e.Message}), so it didn't change it.", e);
        }
    }

    /// <summary>
    /// Where a recorded change stands now (0.8, recovering an interrupted run): in place (the setting holds what the run wrote), not made (it holds its
    /// before-image), or neither (changed since, or unreadable). A reading that fails counts as neither, so a change is never dropped on a failed read.
    /// </summary>
    public ChangeState Check(RecordedChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            return StillAsWritten(change) ? ChangeState.InPlace
                : AtBefore(change) ? ChangeState.NotMade
                : ChangeState.Other;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or ArgumentException or FormatException)
        {
            return ChangeState.Other;
        }
    }

    /// <summary>
    /// Makes a Mesura plan: a copy of the Balanced scheme under the plan's own GUID and name, the plan's values written into the copy
    /// (only settings this PC registers, only those whose requirements hold), then the copy made active. A copy made now needs no
    /// per-value before-image: undoing the run activates the previous scheme and deletes the copy. A copy that already exists (a re-run
    /// after the plan was edited in Windows) records each value it changes. Everything is read back from the scheme.
    /// </summary>
    private bool ApplyMesuraPlan(PowerPlanSetting plan, ChangeList done)
    {
        var power = ReadPowerPlans();
        var baseGuid = plan.BasedOn!;
        if (!power.Schemes.Contains(baseGuid))
        {
            throw new InvalidOperationException("The Balanced power scheme, which the Mesura plan is copied from, isn't on this PC.");
        }

        var created = false;
        if (!power.Schemes.Contains(plan.SchemeGuid))
        {
            done.Add(new RecordedChange(ChangeKind.PowerSchemeCreated, $"power scheme {plan.Name}", null, null, null, null, null, plan.SchemeGuid));
            _writer.DuplicatePowerScheme(baseGuid, plan.SchemeGuid, plan.Name, plan.Description);
            created = true;
            if (!ReadPowerPlans().Schemes.Contains(plan.SchemeGuid))
            {
                throw new InvalidOperationException($"Windows didn't create the power scheme {plan.Name}.");
            }
        }

        foreach (var value in plan.PlanValues)
        {
            if (!RequirementsHold(value.Needs))
            {
                continue; // not for this PC (for example a battery-powered one): left as the Balanced scheme has it
            }

            foreach (var (wanted, dc) in new[] { (value.Ac, false), (value.Dc, true) })
            {
                if (wanted is not { } target)
                {
                    continue;
                }

                var before = dc ? _reader.ReadPowerSettingDc(plan.SchemeGuid, value.Subgroup, value.Setting) : _reader.ReadPowerSetting(plan.SchemeGuid, value.Subgroup, value.Setting);
                if (before is null || before == target)
                {
                    continue; // this PC doesn't register the setting, or it already has the value
                }

                if (!created)
                {
                    done.Add(new RecordedChange(ChangeKind.PowerSetting, $"power: {value.Name} ({(dc ? "on battery" : "on AC")})", null, value.Subgroup, value.Setting, null,
                        before.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), target.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Scheme: plan.SchemeGuid, Dc: dc));
                }

                _writer.SetSchemeValue(plan.SchemeGuid, value.Subgroup, value.Setting, target, dc);
                var after = dc ? _reader.ReadPowerSettingDc(plan.SchemeGuid, value.Subgroup, value.Setting) : _reader.ReadPowerSetting(plan.SchemeGuid, value.Subgroup, value.Setting);
                if (after != target)
                {
                    throw new WindowsWriteException($"Windows didn't keep {value.Name} ({(dc ? "on battery" : "on AC")}) in the Mesura plan.", WindowsFailure.NotKept);
                }
            }
        }

        if (!string.Equals(power.ActiveScheme, plan.SchemeGuid, StringComparison.OrdinalIgnoreCase))
        {
            done.Add(new RecordedChange(ChangeKind.PowerScheme, plan.Target, null, null, null, null, power.ActiveScheme, plan.SchemeGuid));
            _writer.ActivatePowerScheme(plan.SchemeGuid);
            if (!string.Equals(_reader.ReadPower().ActiveScheme, plan.SchemeGuid, StringComparison.OrdinalIgnoreCase))
            {
                throw new WindowsWriteException($"Windows didn't make {plan.Name} active.", WindowsFailure.NotKept);
            }
        }

        return false;
    }

    /// <summary>
    /// Sets an operation's adapter settings adapter by adapter: only on adapters the setting is meant for, only where the driver lists the value, the
    /// before-image first, then the write (the adapter restarts), then an independent read of what the driver now reports and a check that the adapter is
    /// up again. A driver that doesn't keep the value, or an adapter that doesn't come back, fails the operation and what was changed is put back.
    /// </summary>
    private void ApplyAdapters(WindowsOperation op, ChangeList done)
    {
        var adapters = _reader.ReadAdapters() ?? throw new InvalidOperationException("The network adapters couldn't be read, so nothing was changed.");
        foreach (var adapter in adapters)
        {
            foreach (var setting in op.AdapterSettings.Where(s => s.Matches(adapter)))
            {
                var wanted = setting.Wanted(adapter);
                var before = setting.Current(adapter);
                if (wanted is null || before is null || string.Equals(before, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var kind = setting.Kind switch { AdapterSettingKind.Binding => ChangeKind.AdapterBinding, AdapterSettingKind.PowerManagement => ChangeKind.AdapterPower, _ => ChangeKind.AdapterProperty };
                done.Add(new RecordedChange(kind, $"{adapter.Label}: {setting.Key}", null, adapter.InterfaceGuid, setting.Key, null, before, wanted));
                try
                {
                    WriteAdapter(adapter.InterfaceGuid, setting.Kind, setting.Key, wanted);
                }
                catch (WindowsWriteException e)
                {
                    // Product quality, Phase 1 (MQ-07): the failure names the adapter and the one setting of the operation that failed, keeping the writer's classification and text.
                    throw new WindowsWriteException($"{adapter.Label}: {setting.Key} ({before} -> {wanted}): {e.Message}", e.Failure, e.Technical, e);
                }
                catch (InvalidOperationException e)
                {
                    throw new WindowsWriteException($"{adapter.Label}: {setting.Key} ({before} -> {wanted}): {e.Message}", WindowsFailure.ToolFailed, null, e);
                }

                var now = _reader.ReadAdapters()?.FirstOrDefault(a => string.Equals(a.InterfaceGuid, adapter.InterfaceGuid, StringComparison.OrdinalIgnoreCase));
                if (now is null || !string.Equals(setting.Current(now), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    throw new WindowsWriteException($"{adapter.Label}: the driver doesn't report {setting.Key} as {wanted} after the change (it reads {(now is null ? "nothing" : setting.Current(now) ?? "nothing")}; it may refuse or reset the value).", WindowsFailure.NotKept);
                }

                if (adapter.Up && !now.Up)
                {
                    throw new WindowsWriteException($"{adapter.Label} didn't come back up after {setting.Key} was changed.", WindowsFailure.AdapterNotBack);
                }
            }
        }
    }

    /// <summary>
    /// Sets an operation's GPU switches: a fresh reading first (nothing is written on a guess: an unreadable, unsupported or Anti-Lag Next state, or a GPU games don't run on, changes nothing),
    /// then the change with an id made here goes into the journal (1.0 P2: journal-first), then the maker's writer, which keeps its own before-image under that id, writes and has the result read by
    /// an independent session; then this engine reads the switch itself and fails the operation, putting the change back, unless the requested state is in place with the original Anti-Lag level.
    /// </summary>
    /// <returns>Whether a write needs a restart before it is in effect (1.0 P6: AMD SAM).</returns>
    private bool ApplyGpu(WindowsOperation op, ChangeList done)
    {
        var restart = false;
        if (IsNvidiaVrrSet(op))
        {
            // 1.0 P7: the variable-refresh set is one transaction of NVIDIA's settings store (one session, one save), not two writes.
            ApplyNvidiaSet(op.GpuSettings, done);
            return false;
        }

        foreach (var setting in op.GpuSettings)
        {
            if (!setting.IsAntiLag)
            {
                restart |= ApplyGpuValue(setting, done);
                continue;
            }

            var reading = _reader.ReadGpuFeature(setting.Vendor, setting.Feature);
            if (reading is not { Availability: GpuAvailability.Available, Supported: true, Enabled: { } before })
            {
                throw new InvalidOperationException($"{setting.Label} could not be read from the {setting.Vendor.ToUpperInvariant()} driver ({reading?.Note ?? reading?.Availability.ToString() ?? "no answer"}), so nothing was changed.");
            }

            if (reading.Target != GpuTarget.Gaming)
            {
                // 1.0 P1: the evaluation at the start of the run already leaves such an operation out; this is the same rule at the write itself.
                throw new InvalidOperationException($"{reading.GpuName ?? setting.Vendor.ToUpperInvariant()} is not established as the GPU games run on ({reading.TargetNote ?? reading.Target.ToString()}), so {setting.Label} was not changed.");
            }

            if (setting.Enabled && setting.Feature == GpuSetting.AntiLag && reading.Level is not 0)
            {
                throw new InvalidOperationException($"{setting.Label} is not the original (level {(reading.Level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown")}); Mesura never changes Anti-Lag Next, so nothing was changed.");
            }

            if (before == setting.Enabled)
            {
                continue;
            }

            // 1.0 P2, journal-first: the change's id is made here and the change goes into the run's journal (durably, ChangeList) BEFORE the driver is touched; the writer keeps its own
            // record under the same id. A journal that can't keep it stops the write (IOException, nothing changed). Before 1.0 the writer chose the id and the engine recorded it after the write.
            var label = $"{reading.GpuName}: {setting.Label}";
            var changeId = GpuChangeId.New(setting.Feature, DateTimeOffset.UtcNow);
            var change = new RecordedChange(ChangeKind.GpuFeature, label, null, changeId, setting.Target, null, before ? "on" : "off", setting.Enabled ? "on" : "off")
                { DriverVersion = reading.DriverVersion, GpuIdentity = reading.GpuIdentity }; // 1.0 F0 (F0-01): the evidence drift compares later
            done.Add(change);
            try
            {
                _writer.SetGpuFeature(setting.Vendor, setting.Feature, reading.GpuIndex, setting.Enabled, changeId);
            }
            catch (GpuWriteException e) when (e.NothingLeft && AtBefore(change))
            {
                // The writer says nothing it changed remains and a fresh reading shows the state from before (research 12 §4.2 A7): there is nothing to put back, so the run's record
                // doesn't carry a change that never happened. In every other case the change stays, with its undo.
                done.Remove(change);
                throw;
            }

            var now = _reader.ReadGpuFeature(setting.Vendor, setting.Feature);
            if (now is not { Availability: GpuAvailability.Available, Enabled: { } after } || after != setting.Enabled
                || (setting.Feature == GpuSetting.AntiLag && now.Level is not 0))
            {
                throw new InvalidOperationException($"{label}: the driver doesn't report {setting.Label} as {(setting.Enabled ? "on" : "off")} with the original level after the change.");
            }
        }

        return restart;
    }

    /// <summary>
    /// Sets one token inside a shared string value (1.0 P5, research 04 E.2). A fresh reading comes first, and a value that isn't a plain string, or that the strict parser doesn't fully
    /// understand, is left alone (never rewritten). The change, with the whole raw string from before and the token's own value, then goes into the journal; then the string is replaced
    /// only while it still holds what was read, so a change another program made in between is never overwritten; then the whole string is read back.
    /// </summary>
    private void ApplyToken(RegistryTokenSetting token, ChangeList done)
    {
        if (!RegistryTokenSetting.IsAllowed(token.Hive, token.Path, token.Name, token.Key, token.Value))
        {
            // The catalog refuses such an entry already; this is the same rule at the write.
            throw new InvalidOperationException($"{token.Target} = {token.Value} isn't a token Mesura writes, so nothing was changed.");
        }

        var location = $@"{token.Hive}\{token.Path}\{token.Name}";
        var before = _reader.ReadRegistry(token.Hive, token.Path, token.Name);
        if (before.Unreadable)
        {
            throw new InvalidOperationException($"{location} couldn't be read, so it has no before-image; left alone.");
        }

        if (before.ValueExists && before.Kind != RegistryKind.String)
        {
            throw new InvalidOperationException($"{location} holds a value that isn't a plain string, a form Mesura doesn't write; left alone.");
        }

        var raw = before.ValueExists ? before.Value ?? "" : null;
        var plan = TokenWrite.PlanSet(raw, token.Key, token.Value);
        if (plan.AlreadySet)
        {
            return;
        }

        if (plan.CanWrite && plan.Before.TokenValue is null && TokenDefaults.For(token.Key, _reader) is { Knowledge: not TokenDefaultKnowledge.NotGoverned } fallback)
        {
            // 1.0 F0 (F4-01), the same rule at the write as in the evaluation: a missing entry is Windows' default. It is never written over on a guess, and never written when the
            // default is already the wanted value (the entry is only ever changed from an explicit other value, the way Settings does it).
            if (fallback.Knowledge == TokenDefaultKnowledge.Known && string.Equals(fallback.Value, token.Value, StringComparison.Ordinal))
            {
                return;
            }

            throw new InvalidOperationException($"{token.Key} has no entry in {location}, and Windows' default for it is not known on this build, so it was left as it is.");
        }

        if (!plan.CanWrite)
        {
            throw new InvalidOperationException($"{location} is in a form Mesura doesn't understand ({plan.Problem}), so it was left as it is.");
        }

        done.Add(new RecordedChange(ChangeKind.RegistryToken, token.Target, token.Hive, token.Path, token.Name, RegistryKind.String, raw, plan.NewRaw, RegistryKind.String,
            KeyCreated: !before.KeyExists, UserSid: token.Hive == "HKCU" ? _reader.User.Sid : null,
            Token: token.Key, TokenBefore: plan.Before.TokenValue, TokenAfter: token.Value));
        _writer.ReplaceRegistryString(token.Hive, token.Path, token.Name, raw, plan.NewRaw);
        var now = _reader.ReadRegistry(token.Hive, token.Path, token.Name);
        if (now is not { ValueExists: true, Kind: RegistryKind.String } || !string.Equals(now.Value, plan.NewRaw, StringComparison.Ordinal))
        {
            throw new WindowsWriteException($"Windows didn't keep {token.Target} (the value reads differently after the write).", WindowsFailure.NotKept);
        }
    }

    /// <summary>The token string as it is now, parsed; <c>null</c> when it can't be read, isn't a plain string or isn't in the token format (so nothing about it is assumed).</summary>
    private TokenString? TokensNow(RecordedChange change)
    {
        var now = _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!);
        if (now.Unreadable || (now.ValueExists && now.Kind != RegistryKind.String))
        {
            return null;
        }

        return TokenString.TryParse(now.ValueExists ? now.Value ?? "" : null, out _);
    }

    private bool TokenIs(RecordedChange change, string? value) =>
        change.Token is not null && TokensNow(change) is { } now && string.Equals(now.Get(change.Token), value, StringComparison.Ordinal);

    /// <summary>What undoing a token change writes, from a fresh reading: the string it must still hold, the string to write (<c>null</c> deletes the value), and whether the key goes too.</summary>
    private sealed record TokenRestore(string? Expected, string? Replacement, bool DeleteKey);

    /// <summary>
    /// Plans the undo of a token change (research 04 E.2): the record must be one Mesura could have made (<see cref="TokenWrite.IsConsistent"/>), and then from a fresh reading the whole
    /// string comes back when nothing changed since, only the token when other tokens did; when the token itself was changed since, or the value is no longer understood, nothing is written
    /// and the reason is thrown.
    /// </summary>
    private TokenRestore PlanTokenRestore(RecordedChange change)
    {
        string? problem = "not the Windows graphics settings string";
        if (!RegistryTokenSetting.IsLocation(change.Hive, change.Path, change.Name)
            || !TokenWrite.IsConsistent(change.Before, change.After, change.Token, change.TokenBefore, change.TokenAfter, out problem))
        {
            throw new InvalidOperationException($"{change.Target}: the record isn't one Mesura could have made ({problem}), so nothing was changed.");
        }

        var now = _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!);
        if (now.Unreadable)
        {
            throw new InvalidOperationException($"{change.Target} couldn't be read, so it was left as it is.");
        }

        if (now.ValueExists && now.Kind != RegistryKind.String)
        {
            throw new InvalidOperationException($"{change.Target} no longer holds a plain string, so it was left as it is.");
        }

        var current = now.ValueExists ? now.Value ?? "" : null;
        var plan = TokenWrite.PlanUndo(current, change.After, change.Token!, change.TokenAfter, new TokenBefore(change.Before, change.TokenBefore));
        if (plan.Kind == TokenUndoKind.Skip)
        {
            throw new InvalidOperationException($"{change.Target}: {plan.Reason}.");
        }

        return new TokenRestore(current, plan.DeleteValue ? null : plan.NewRaw, plan.DeleteValue && change.KeyCreated);
    }

    private void RestoreToken(RecordedChange change, TokenRestore restore)
    {
        _writer.ReplaceRegistryString(change.Hive!, change.Path!, change.Name!, restore.Expected, restore.Replacement);
        if (restore.DeleteKey)
        {
            _writer.DeleteRegistryKeyIfEmpty(change.Hive!, change.Path!);
        }

        var now = _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!);
        var kept = restore.Replacement is null
            ? now is { ValueExists: false, Unreadable: false }
            : now is { ValueExists: true, Kind: RegistryKind.String } && string.Equals(now.Value, restore.Replacement, StringComparison.Ordinal);
        if (!kept)
        {
            throw new WindowsWriteException($"Windows didn't keep {change.Target} as it was put back (the value reads differently).", WindowsFailure.NotKept);
        }
    }

    /// <summary>
    /// Sets one GPU setting with a value (1.0 P6: NVIDIA's Base Profile settings through the P3 writer, AMD's frame rate target, SAM and FreeSync through the P4 writer), with the P2 contract:
    /// <list type="number">
    /// <item>A fresh reading of the setting on the gaming GPU (nothing is written on a guess, to a GPU games don't use, or where NVIDIA's global profile isn't the Base Profile).</item>
    /// <item>For the variable-refresh set, the display is read again here and every condition of policy 11 §3 must still hold; the cap is worked out from this reading, never from the plan's.</item>
    /// <item>The change, with an id made here, goes into the journal before the writer is called; the writer keeps its own record under that id, writes and reads back in a new session.</item>
    /// <item>The engine reads the setting itself afterwards and fails the operation (putting back what it changed) unless it shows exactly the value written.</item>
    /// </list>
    /// </summary>
    /// <returns>Whether the driver says the change is in effect only after a restart (then the reading may still show the state from before, and the run says a restart is needed).</returns>
    private bool ApplyGpuValue(GpuSetting setting, ChangeList done)
    {
        if (!GpuSetting.IsAllowed(setting))
        {
            throw new InvalidOperationException($"'{setting.Target} {setting.Value}' isn't a GPU setting Mesura writes, so nothing was changed.");
        }

        var reading = _reader.ReadGpuFeature(setting.Vendor, setting.Feature);
        if (reading is not { Availability: GpuAvailability.Available, Supported: true, State: { } before })
        {
            throw new InvalidOperationException($"{setting.Label} could not be read from the {setting.Vendor.ToUpperInvariant()} driver ({reading?.Note ?? reading?.Availability.ToString() ?? "no answer"}), so nothing was changed.");
        }

        if (reading.ReasonCode is not null)
        {
            throw new InvalidOperationException($"{reading.Note ?? setting.Label + " can't be set here"} Nothing was changed.");
        }

        if (reading.Target != GpuTarget.Gaming)
        {
            throw new InvalidOperationException($"{reading.GpuName ?? setting.Vendor.ToUpperInvariant()} is not established as the GPU games run on ({reading.TargetNote ?? reading.Target.ToString()}), so {setting.Label} was not changed.");
        }

        // Policy 11: the cap, and NVIDIA's V-Sync beside it, are written only while the set's conditions hold now, read again just before the write.
        Mesura.Core.GpuControl.DisplaySyncVerdict? sync = null;
        var vsync = setting.IsNvidia && setting.Feature.Equals("vsync", StringComparison.OrdinalIgnoreCase);
        if (setting.Computed || vsync)
        {
            sync = _reader.ReadDisplaySync() is { } facts ? Mesura.Core.GpuControl.DisplaySync.Assess(facts) : null;
            if (sync is not { SetHolds: true })
            {
                throw new InvalidOperationException($"The variable-refresh set's conditions don't hold now (one active display on the gaming GPU, variable refresh already on, the highest refresh rate), so {setting.Label} was not changed.");
            }
        }

        var cap = sync?.Cap;
        var desired = setting.DesiredState(cap) ?? throw new InvalidOperationException($"The value for {setting.Label} couldn't be worked out, so nothing was changed.");
        if (string.Equals(before, desired, StringComparison.Ordinal))
        {
            return false;
        }

        uint? value = setting.Computed ? (uint)cap!.Value
            : setting.IsNvidia ? Mesura.Core.GpuControl.DrsSettings.ByKey(setting.Feature)?.Parse(setting.Value)
            : null;
        var label = $"{reading.GpuName ?? setting.Vendor.ToUpperInvariant()}: {setting.Label}";
        var changeId = GpuChangeId.New(IdWord(setting), DateTimeOffset.UtcNow);
        var change = new RecordedChange(ChangeKind.GpuFeature, label, null, changeId, setting.Target, null, before, desired)
            { DriverVersion = reading.DriverVersion, GpuIdentity = reading.GpuIdentity }; // 1.0 F0 (F0-01)
        done.Add(change); // journal-first (P2): on disk before the writer is called
        GpuWriteResult result;
        try
        {
            result = _writer.SetGpuValue(new GpuWriteRequest(setting.Vendor, setting.Feature, reading.GpuIndex, setting.Enabled, value, reading.DisplayIndex, sync?.RefreshHz), changeId);
        }
        catch (GpuWriteException e) when (e.NothingLeft && AtBefore(change))
        {
            done.Remove(change);
            throw;
        }

        if (result.RestartNeeded)
        {
            // The writer kept the change and its record; the driver applies it at the next start of Windows, so the reading now may still show the state from before. The run says a
            // restart is needed rather than calling it in effect. 1.0 F3 (F3-04): the run's record marks the change as waiting, so an undo before the restart still reaches it and doesn't
            // call the state from before a change made by someone else.
            done[done.IndexOf(change)] = change with { PendingRestart = true };
            return true;
        }

        if (_reader.ReadGpuFeature(setting.Vendor, setting.Feature) is not { Availability: GpuAvailability.Available, State: { } after } || !string.Equals(after, desired, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{label}: the driver doesn't report {WindowsEvaluator.GpuStateWords(desired)} after the change.");
        }

        return false;
    }

    /// <summary>1.0 F3 (F3-04): what an undo says of a change that was waiting for a restart (AMD SmartAccess Memory) when it is withdrawn.</summary>
    public const string PendingRestartWithdrawn = "The change was waiting for a restart and still read as before; that is Mesura's own change, not one made by someone else, and it was withdrawn so the state from before stays after the restart.";

    /// <summary>Whether an operation is NVIDIA's variable-refresh set (the frame limit at the cap and V-Sync, policy 11 §3), which the catalog only allows in that shape.</summary>
    public static bool IsNvidiaVrrSet(WindowsOperation op)
    {
        ArgumentNullException.ThrowIfNull(op);
        return op.GpuSettings.Count > 0 && op.GpuSettings.All(g => g.IsNvidia) && op.GpuSettings.Any(g => g.Feature.Equals("vsync", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 1.0 P7: NVIDIA's variable-refresh set as one transaction. Each setting is read fresh on the gaming GPU, the display conditions are read again here and must all hold, the cap is worked out
    /// from this reading; then every change that is needed goes into the journal (each with its own id) <b>before</b> the writer is called once for all of them. The writer stages them in one DRS
    /// session and commits them with one save, reads both back in a new session, and puts both back unless both are in place. Afterwards this engine reads each itself; anything but both as
    /// written fails the operation, and the operation's undo puts back whatever is in place.
    /// </summary>
    private void ApplyNvidiaSet(IReadOnlyList<GpuSetting> settings, ChangeList done)
    {
        var readings = new List<(GpuSetting Setting, GpuFeatureReading Reading, string Before)>();
        foreach (var setting in settings)
        {
            if (!GpuSetting.IsAllowed(setting))
            {
                throw new InvalidOperationException($"'{setting.Target} {setting.Value}' isn't a GPU setting Mesura writes, so nothing was changed.");
            }

            var reading = _reader.ReadGpuFeature(setting.Vendor, setting.Feature);
            if (reading is not { Availability: GpuAvailability.Available, Supported: true, State: { } before })
            {
                throw new InvalidOperationException($"{setting.Label} could not be read from the NVIDIA driver ({reading?.Note ?? reading?.Availability.ToString() ?? "no answer"}), so nothing was changed.");
            }

            if (reading.ReasonCode is not null)
            {
                throw new InvalidOperationException($"{reading.Note ?? setting.Label + " can't be set here"} Nothing was changed.");
            }

            if (reading.Target != GpuTarget.Gaming)
            {
                throw new InvalidOperationException($"{reading.GpuName ?? "The NVIDIA GPU"} is not established as the GPU games run on ({reading.TargetNote ?? reading.Target.ToString()}), so the variable-refresh set was not changed.");
            }

            readings.Add((setting, reading, before));
        }

        var sync = _reader.ReadDisplaySync() is { } facts ? Mesura.Core.GpuControl.DisplaySync.Assess(facts) : null;
        if (sync is not { SetHolds: true, Cap: { } cap, RefreshHz: { } refresh })
        {
            throw new InvalidOperationException("The variable-refresh set's conditions don't hold now (one active display on the gaming GPU, variable refresh already on, the highest refresh rate), so nothing was changed.");
        }

        var items = new List<(GpuWriteRequest Request, string ChangeId)>();
        var changes = new List<(RecordedChange Change, string Desired, GpuSetting Setting)>();
        var at = DateTimeOffset.UtcNow;
        foreach (var (setting, reading, before) in readings)
        {
            var desired = setting.DesiredState(cap) ?? throw new InvalidOperationException($"The value for {setting.Label} couldn't be worked out, so nothing was changed.");
            if (string.Equals(before, desired, StringComparison.Ordinal))
            {
                continue;
            }

            uint? value = setting.Computed ? (uint)cap : Mesura.Core.GpuControl.DrsSettings.ByKey(setting.Feature)?.Parse(setting.Value);
            var changeId = GpuChangeId.New(IdWord(setting), at = at.AddTicks(1)); // distinct ids within the set
            var label = $"{reading.GpuName ?? "NVIDIA"}: {setting.Label}";
            changes.Add((new RecordedChange(ChangeKind.GpuFeature, label, null, changeId, setting.Target, null, before, desired)
                { DriverVersion = reading.DriverVersion, GpuIdentity = reading.GpuIdentity }, desired, setting)); // 1.0 F0 (F0-01)
            items.Add((new GpuWriteRequest(setting.Vendor, setting.Feature, reading.GpuIndex, setting.Enabled, value, null, refresh), changeId));
        }

        if (changes.Count == 0)
        {
            return;
        }

        foreach (var (change, _, _) in changes)
        {
            done.Add(change); // journal-first: every half on disk before the driver is touched
        }

        try
        {
            _writer.SetGpuSet(items);
        }
        catch (GpuWriteException e) when (e.NothingLeft && changes.All(c => AtBefore(c.Change)))
        {
            foreach (var (change, _, _) in changes)
            {
                done.Remove(change);
            }

            throw;
        }

        foreach (var (change, desired, setting) in changes)
        {
            if (_reader.ReadGpuFeature(setting.Vendor, setting.Feature) is not { Availability: GpuAvailability.Available, State: { } after } || !string.Equals(after, desired, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{change.Target}: the driver doesn't report {WindowsEvaluator.GpuStateWords(desired)} after the set was written.");
            }
        }
    }

    /// <summary>The word of a GPU change id, as each writer checks it: NVIDIA's records end in <c>-gpu-nvidia</c>; AMD's in the feature's own name (<c>-gpu-frameratetarget</c>).</summary>
    public static string IdWord(GpuSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return setting.IsNvidia ? GpuSetting.Nvidia : setting.Feature.ToLowerInvariant() switch
        {
            GpuSetting.FrameRateTarget => "frameratetarget",
            GpuSetting.SmartAccessMemory => "smartaccessmemory",
            _ => setting.Feature.ToLowerInvariant(),
        };
    }

    private string? ReadGpuValue(RecordedChange change)
    {
        var parts = (change.Name ?? "").Split(' ', 2);
        return parts.Length == 2 && _reader.ReadGpuFeature(parts[0], parts[1]) is { Availability: GpuAvailability.Available } reading
            ? reading.State ?? (reading.Enabled is { } on ? (on ? "on" : "off") : null)
            : null;
    }

    private void WriteAdapter(string interfaceGuid, AdapterSettingKind kind, string key, string value)
    {
        switch (kind)
        {
            case AdapterSettingKind.Binding:
                _writer.SetAdapterBinding(interfaceGuid, key, bool.Parse(value));
                break;
            case AdapterSettingKind.PowerManagement:
                _writer.SetAdapterPower(interfaceGuid, bool.Parse(value));
                break;
            default:
                _writer.SetAdapterProperty(interfaceGuid, key, value);
                break;
        }
    }

    private string? ReadAdapterValue(RecordedChange change)
    {
        var adapter = _reader.ReadAdapters()?.FirstOrDefault(a => string.Equals(a.InterfaceGuid, change.Path, StringComparison.OrdinalIgnoreCase));
        if (adapter is null)
        {
            return null;
        }

        return change.Kind switch
        {
            ChangeKind.AdapterBinding => adapter.Bindings.TryGetValue(change.Name!, out var on) ? on.ToString() : null,
            ChangeKind.AdapterPower => adapter.AllowTurnOff?.ToString(),
            _ => adapter.Properties.TryGetValue(change.Name!, out var p) ? p.RegistryValue : null,
        };
    }

    private bool RequirementsHold(IReadOnlyList<DeviceRequirement> needs) =>
        needs.All(n => WindowsEvaluator.RequirementHolds(n, _reader) == true);

    private static string AbsentNote(OperationEvaluation evaluation)
    {
        var absent = evaluation.Items.Where(i => !i.Present).Select(i => i.Target).ToList();
        return absent.Count == 0 ? "" : $" Not present here, left out: {string.Join(", ", absent)}.";
    }

    private static string Settings(int count) => count == 1 ? "the 1 setting" : $"the {count} settings";

    /// <summary>
    /// Puts back changes made so far in a failed operation and reads each one again (MQ-06). Returns the ones it couldn't put back or that don't read as before
    /// afterwards (kept in the record), and how many are Windows features, which go back only after a restart and can't be read back before it.
    /// </summary>
    private (List<RecordedChange> Stuck, int AfterRestart) Undo(ChangeList done)
    {
        var stuck = new List<RecordedChange>();
        var afterRestart = 0;
        foreach (var change in Enumerable.Reverse(done))
        {
            try
            {
                Restore(change);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException
                or System.Security.SecurityException or ArgumentException)
            {
                stuck.Insert(0, change);
                continue;
            }

            switch (CheckRestored(change).State)
            {
                case RestoreState.Confirmed:
                    break;
                case RestoreState.AfterRestart:
                    afterRestart++;
                    break;
                default:
                    stuck.Insert(0, change);
                    break;
            }
        }

        return (stuck, afterRestart);
    }

    /// <summary>What a new reading shows after a change was put back.</summary>
    private enum RestoreState
    {
        /// <summary>The setting reads as before the change.</summary>
        Confirmed,

        /// <summary>A Windows feature: dism took the request, and Windows completes it at the next restart; it can't be read back before then.</summary>
        AfterRestart,

        /// <summary>The setting reads another value: the put-back didn't take.</summary>
        Differs,

        /// <summary>The setting couldn't be read, so the put-back can't be confirmed.</summary>
        Unreadable,
    }

    /// <summary>
    /// Reads a setting again after <see cref="Restore"/> (product quality, Phase 1, MQ-06): a put-back counts only when the setting reads as its recorded before-image,
    /// judged by the same reading an undo of the undo would use (<see cref="StillAsWritten"/> of the change the other way round). Two kinds confirm themselves:
    /// a token change (<see cref="RestoreToken"/> reads back and throws) and a GPU change (the GPU writer reads its own put-back in a new session and returns only
    /// when that reading shows the state from before). A Windows feature can't be read back until a restart (dism finishes it then, and the reader keeps one
    /// feature list per pass).
    /// </summary>
    private (RestoreState State, string? Detail) CheckRestored(RecordedChange change)
    {
        switch (change.Kind)
        {
            case ChangeKind.RegistryToken or ChangeKind.GpuFeature:
                return (RestoreState.Confirmed, null);
            case ChangeKind.Feature:
                return (RestoreState.AfterRestart, null);
        }

        try
        {
            if (change.Kind == ChangeKind.Registry && _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!).Unreadable)
            {
                return (RestoreState.Unreadable, "the value can't be read");
            }

            if (change.Kind == ChangeKind.PowerSchemeCreated && _reader.ReadPower().Schemes.Count == 0)
            {
                return (RestoreState.Unreadable, "the power plans can't be read");
            }

            if (StillAsWritten(Reversed(change)))
            {
                return (RestoreState.Confirmed, null);
            }

            // A reading that gives nothing (an adapter that isn't listed, a netsh value that can't be read) is not evidence of another value: unconfirmed, never "differs".
            return ReadNow(change) is { } now
                ? (RestoreState.Differs, $"it reads '{now}', not '{change.Before ?? "(no value)"}'")
                : change.Kind is ChangeKind.Registry or ChangeKind.PowerSchemeCreated or ChangeKind.Appx
                    ? (RestoreState.Differs, $"it doesn't read '{change.Before ?? "(no value)"}'")
                    : (RestoreState.Unreadable, "it couldn't be read");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or ArgumentException or FormatException)
        {
            return (RestoreState.Unreadable, e.Message);
        }
    }

    /// <summary>Which setting a change is about, whatever its values.</summary>
    internal static (ChangeKind, string, string?, string?, string?, string?, bool) Setting(RecordedChange c) =>
        (c.Kind, c.Kind is ChangeKind.Registry or ChangeKind.PowerScheme ? "" : c.Target, c.Hive?.ToUpperInvariant(), c.Path?.ToUpperInvariant(), c.Name?.ToUpperInvariant(), c.Scheme?.ToUpperInvariant(), c.Dc);

    /// <summary>A change the other way round, as an undo records it: its "after" is the value put back.</summary>
    private static RecordedChange Reversed(RecordedChange change) => change with
    {
        Before = change.After,
        After = change.Before,
        RegistryKind = change.WrittenKind ?? change.RegistryKind,
        WrittenKind = change.RegistryKind,
        KeyCreated = false,
        PendingRestart = false,
        LeftForUndo = false,
        WrittenUtc = null,
    };

    /// <summary>The value a setting reads now, for saying what a put-back left (only the kinds whose reading is one plain value); <c>null</c> otherwise.</summary>
    private string? ReadNow(RecordedChange change) => change.Kind switch
    {
        ChangeKind.Registry => _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!) is { ValueExists: true } r ? r.Value : "(no value)",
        ChangeKind.Service => _reader.ReadService(change.Name!).Start?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ChangeKind.Task => _reader.ReadTask(change.Path!).ToString(),
        ChangeKind.TcpGlobal => _reader.ReadTcpGlobal(change.Name!),
        ChangeKind.SystemSetting => _reader.ReadSystemSetting(change.Path!, change.Name!),
        ChangeKind.PowerSetting when change.Scheme is not null => ReadPowerValue(change)?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ChangeKind.PowerScheme => _reader.ReadPower().ActiveScheme,
        ChangeKind.AdapterProperty or ChangeKind.AdapterBinding or ChangeKind.AdapterPower => ReadAdapterValue(change),
        _ => null,
    };

    /// <summary>Reverts the changes a run recorded, newest first, where each setting still holds what the run wrote. The only overload production code may call.</summary>
    /// <param name="journal">
    /// Where each restore is kept before it is made, recorded the other way round as the undo run records it (0.8), so an undo that is interrupted
    /// leaves a trace too. The original record is untouched either way, so an interrupted undo can always be run again: what it already put back is
    /// no longer at the value the run wrote and is skipped.
    /// </param>
    /// <param name="around">
    /// What the rest of the history says about these settings (<see cref="Setup.UndoHistory.Around"/>). A run of several sittings can hold a change that goes back to a value one of them wrote in between, which isn't the value the
    /// user had. While that other run is in force the value goes back to it and the older change of the same setting stays open; once it is undone the change in between is passed over and the older one
    /// brings the original back. A power plan another run would go back to isn't deleted.
    /// </param>
    public IReadOnlyList<WindowsOpOutcome> Revert(IEnumerable<WindowsOpOutcome> recorded, IChangeJournal journal, Setup.UndoSurroundings? around = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return RevertCore(recorded, journal, around ?? Setup.UndoSurroundings.None);
    }

    /// <summary>
    /// The same without a journal, for tests that check only the engine's logic. <b>Banned in production code</b> (<c>BannedSymbols.txt</c>, RS0030): an
    /// undo that changes a real PC must pass its journal.
    /// </summary>
    public IReadOnlyList<WindowsOpOutcome> Revert(IEnumerable<WindowsOpOutcome> recorded) => RevertCore(recorded, null, Setup.UndoSurroundings.None);

    private IReadOnlyList<WindowsOpOutcome> RevertCore(IEnumerable<WindowsOpOutcome> recorded, IChangeJournal? journal, Setup.UndoSurroundings around)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        Setup.ValueOrigin? OriginOf(RecordedChange change) => around.Origins.GetValueOrDefault(change);   // null: the value it goes back to is the user's own
        // A plan this run made is still needed when a later run switched away from it to the plan in use now: that run's undo goes back to it. One whose plan isn't in use has nothing to switch back.
        bool NeededByOther(string plan) => around.LaterPlanSwitches.Any(c => string.Equals(c.Before, plan, StringComparison.OrdinalIgnoreCase) && StillAsWritten(c));
        using var lease = _writer.BeginWrites("undo");
        if (!lease.Acquired)
        {
            // 1.0 F0 (F0-03): another change is running; the record is untouched, so the undo can simply be run again.
            return [.. recorded.Reverse().Where(s => s.Changes.Count > 0).Select(s => s with { Status = WindowsOpStatus.Failed, Detail = WriteLease.BusyDetail(lease), Changes = [] })];
        }

        var outcomes = new List<WindowsOpOutcome>();
        foreach (var step in recorded.Reverse().Where(s => s.Changes.Count > 0))
        {
            if (step.Changes.Any(c => c.Hive == "HKCU" && !string.Equals(c.UserSid, _reader.User.Sid, StringComparison.OrdinalIgnoreCase)))
            {
                outcomes.Add(step with
                {
                    Status = WindowsOpStatus.Blocked,
                    Detail = _reader.User.Resolved
                        ? "These per-user settings were changed for another Windows user; revert them while that user is signed in."
                        : $"Blocked: {_reader.User.Reason}",
                    Changes = [],
                });
                continue;
            }

            // Built-in apps (0.9): Windows registers an app again for the account that asks, so the undo runs only as the signed-in user it was removed for.
            // A record from before 0.9 names no user; it is still refused while Mesura runs as another account.
            if (step.Changes.Any(c => c.Kind == ChangeKind.Appx)
                && (!_reader.User.ProcessIsUser
                    || step.Changes.Any(c => c.Kind == ChangeKind.Appx && c.UserSid is not null && !string.Equals(c.UserSid, _reader.User.Sid, StringComparison.OrdinalIgnoreCase))))
            {
                outcomes.Add(step with
                {
                    Status = WindowsOpStatus.Blocked,
                    Detail = !_reader.User.ProcessIsUser
                        ? WindowsEvaluator.OtherAccountReason(_reader.User) + " Nothing was put back."
                        : "These apps were removed for another Windows user; put them back while that user is signed in and runs Mesura.",
                    Changes = [],
                });
                continue;
            }

            if (_trusted is not null && Undeclared(step) is { } undeclared)
            {
                outcomes.Add(step with
                {
                    Status = WindowsOpStatus.Blocked,
                    Detail = $"Not undone: the record names {undeclared}, which this operation does not change in this version of Mesura (the history file was altered, or comes from another version). Nothing was changed.",
                    Changes = [],
                });
                continue;
            }

            if (step.Changes.Any(c => c.NeedsElevation) && !_reader.IsElevated)
            {
                outcomes.Add(step with { Status = WindowsOpStatus.NeedsElevation, Detail = "Reverting machine-wide settings needs administrator rights; nothing was changed.", Changes = [] });
                continue;
            }

            var reverted = new List<RecordedChange>();
            var skipped = new List<LeftChange>();
            var failures = new List<string>();
            var unconfirmed = new List<string>();
            var afterRestart = 0;
            string? failure = null;
            var withdrawn = 0;
            var settled = new HashSet<(ChangeKind, string, string?, string?, string?, string?, bool)>();
            var changes = step.Changes.Reverse().ToList();
            for (var at = 0; at < changes.Count; at++)
            {
                var change = changes[at];
                if (OriginOf(change) is { GoneSince: true } && StillAsWritten(change))
                {
                    // It would bring back what another run wrote, and that run was undone since: an older change of the same setting knows the value from before both.
                    if (changes.Skip(at + 1).Any(older => Setting(older) == Setting(change) && string.Equals(older.After, change.After, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    skipped.Add(new LeftChange(change.Target, LeftReason.AlreadyBack)); // when Mesura wrote that value too, it is in another record, with an undo of its own
                    continue;
                }

                if (change is { Kind: ChangeKind.PowerSchemeCreated, After: { } plan } && NeededByOther(plan))
                {
                    skipped.Add(new LeftChange(change.Target, LeftReason.Changed)); // the undo of the run that switched away from it needs it; this run's own is offered again afterwards
                    continue;
                }

                if (!StillAsWritten(change) && !LeftForUndoOpen(change))
                {
                    var left = WhyLeft(change);
                    if (left == LeftReason.Changed && change.Kind == ChangeKind.PowerSchemeCreated && skipped.Any(s => s.Why == LeftReason.Unreadable))
                    {
                        left = LeftReason.Unreadable; // still the plan in use, only because the switch back from it wasn't made: nobody changed it
                    }

                    // A setup of several sittings can hold two changes of one setting: written, given another value by the user, written again. The newer one is back at that value, and it is the
                    // user's: the older change was over long before this undo, so it is nothing left to do and nothing changed since.
                    if (left == LeftReason.Changed && settled.Contains(Setting(change)))
                    {
                        left = LeftReason.AlreadyBack;
                    }

                    if (left == LeftReason.AlreadyBack && OriginOf(change) is not { Between: true })
                    {
                        settled.Add(Setting(change));
                    }

                    skipped.Add(new LeftChange(change.Target, left));
                    continue;
                }

                // 1.0 F3 (F3-04): still waiting for its restart now (reads as before, not as written), so the undo withdraws it rather than undoing a change in effect.
                var waiting = change.Kind == ChangeKind.GpuFeature && change.PendingRestart && !string.Equals(ReadGpuValue(change), change.After, StringComparison.OrdinalIgnoreCase);

                try
                {
                    // 1.0 P5: a token change is planned from a fresh reading first, so the record of the revert says exactly what it writes (the whole string, or only the token).
                    var token = change.Kind == ChangeKind.RegistryToken ? PlanTokenRestore(change) : null;

                    // Recorded the other way round, so reverting this revert run restores the run's values again.
                    var restore = token is not null
                        ? change with
                        {
                            Before = token.Expected,
                            After = token.Replacement,
                            TokenBefore = change.TokenAfter,
                            TokenAfter = change.TokenBefore,
                            RegistryKind = RegistryKind.String,
                            WrittenKind = RegistryKind.String,
                            KeyCreated = false,
                            WrittenUtc = null,
                        }
                        : change with
                        {
                            Before = change.After,
                            After = change.Before,
                            RegistryKind = change.WrittenKind ?? change.RegistryKind,
                            WrittenKind = change.RegistryKind,
                            KeyCreated = false,
                            PendingRestart = false,
                            LeftForUndo = false,
                            WrittenUtc = null,
                        };
                    if (journal is not null)
                    {
                        Keep(journal, step.OperationId, step.Name, step.Activation, restore);
                    }

                    if (token is not null)
                    {
                        RestoreToken(change, token);
                    }
                    else
                    {
                        Restore(change);
                    }

                    // Product quality, Phase 1 (MQ-06): "restored" only when a new reading shows the value from before. One that reads otherwise is a failure and
                    // isn't in this undo's record, so the run's own record still offers it to Undo; one that can't be read is recorded (it was written) but not called restored.
                    var (check, why) = CheckRestored(change);
                    switch (check)
                    {
                        case RestoreState.Differs:
                            failures.Add($"{change.Target}: put back, but {why}");
                            failure ??= WindowsFailure.NotKept;
                            continue;
                        case RestoreState.Unreadable:
                            unconfirmed.Add($"{change.Target} ({why})");
                            break;
                        case RestoreState.AfterRestart:
                            afterRestart++;
                            break;
                        default:
                            if (OriginOf(change) is not { Between: true })
                            {
                                settled.Add(Setting(change));
                            }

                            break;
                    }

                    reverted.Add(restore);
                    withdrawn += waiting ? 1 : 0;
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidOperationException
                    or System.Security.SecurityException or ArgumentException)
                {
                    failures.Add($"{change.Target}: {(e is WindowsWriteException w ? w.WithTechnical : e.Message)}");
                    failure ??= e switch
                    {
                        WindowsWriteException w2 => w2.Failure,
                        UnauthorizedAccessException or System.Security.SecurityException => WindowsFailure.AccessDenied,
                        _ => null,
                    };
                }
            }

            var status = failures.Count > 0 ? WindowsOpStatus.Failed
                : unconfirmed.Count > 0 ? WindowsOpStatus.Unknown
                : reverted.Count > 0 ? WindowsOpStatus.Reverted
                : WindowsOpStatus.RevertSkipped;
            var parts = new List<string>();
            var confirmed = reverted.Count - unconfirmed.Count - afterRestart;
            if (confirmed > 0)
            {
                parts.Add($"{confirmed} setting(s) restored, and a new reading shows them as before");
            }

            if (afterRestart > 0)
            {
                parts.Add($"{afterRestart} Windows feature(s) put back; Windows completes that at the next restart, so it can't be read back yet");
            }

            if (unconfirmed.Count > 0)
            {
                parts.Add($"put back, but couldn't be read again to confirm: {string.Join(", ", unconfirmed)}");
            }

            // Product quality, Phase 2: a setting left alone says why, from a reading; an adapter that isn't here now is never called "changed since".
            foreach (var (why, words) in new[]
            {
                (LeftReason.AlreadyBack, "already as before the run, nothing to do"),
                (LeftReason.Changed, "changed since the run, left as they are"),
                (LeftReason.Gone, "not on this PC now (the device or the driver's setting is gone), nothing written"),
                (LeftReason.Unreadable, "couldn't be read now, left as they are (Undo can be run again)"),
            })
            {
                var these = skipped.Where(s => s.Why == why).Select(s => s.Target).ToList();
                if (these.Count > 0)
                {
                    parts.Add($"{words}: {string.Join(", ", these)}");
                }
            }

            parts.AddRange(failures);
            var detail = string.Join("; ", parts) + ".";
            if (VrrSetUndo.HalfLeft(step.Changes, reverted) is { } halfLeft)
            {
                detail += " " + VrrSetUndo.English(halfLeft); // 1.0 F2 (F2-02, policy 11 §6)
            }

            if (withdrawn > 0)
            {
                detail += " " + PendingRestartWithdrawn; // 1.0 F3 (F3-04)
            }

            var activation = afterRestart > 0 && step.Activation != Activation.Reboot ? Activation.Reboot : step.Activation;
            outcomes.Add(new WindowsOpOutcome(step.OperationId, step.Name, status, detail, activation, reverted, status == WindowsOpStatus.Failed ? failure : null,
                skipped.Count > 0 ? skipped : null));
        }

        return outcomes;
    }

    /// <summary>
    /// Why an undo leaves a change alone (product quality, Phase 2), from a reading: the device or the driver's setting is gone, the setting can't be read, it reads as
    /// before the run, or it reads a third value. A reading that fails is "unreadable", never "changed".
    /// </summary>
    private string WhyLeft(RecordedChange change)
    {
        try
        {
            switch (change.Kind)
            {
                case ChangeKind.AdapterProperty or ChangeKind.AdapterBinding or ChangeKind.AdapterPower:
                    if (_reader.ReadAdapters() is not { } adapters)
                    {
                        return LeftReason.Unreadable;
                    }

                    if (!adapters.Any(a => string.Equals(a.InterfaceGuid, change.Path, StringComparison.OrdinalIgnoreCase)) || ReadAdapterValue(change) is null)
                    {
                        return LeftReason.Gone;
                    }

                    break;
                case ChangeKind.Registry when _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!) is { Unreadable: true }:
                    return LeftReason.Unreadable;
                case ChangeKind.SystemSetting or ChangeKind.TcpGlobal when ReadNow(change) is null:
                    return LeftReason.Unreadable; // a tool that answered nothing, or in words Mesura doesn't read (S-03): not "changed since"
                case ChangeKind.PowerScheme or ChangeKind.PowerSchemeCreated
                    when _reader.ReadPower() is { ActiveScheme: null } or { Schemes.Count: 0 } || StillAsWritten(change):
                    return LeftReason.Unreadable; // no answer now, or none a moment ago when the undo asked
            }

            return AtBefore(change) ? LeftReason.AlreadyBack : LeftReason.Changed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or ArgumentException or FormatException)
        {
            return LeftReason.Unreadable;
        }
    }

    private string? Undeclared(WindowsOpOutcome step)
    {
        // An operation the build holds back (1.0 P5: until it is validated on hardware) is still built in: a change it made while switched on is undone from its declaration.
        var operation = _trusted!.ById(step.OperationId) ?? WindowsCatalog.WithheldById(step.OperationId) ?? WindowsCatalog.Retired.ById(step.OperationId);
        foreach (var change in step.Changes)
        {
            if (operation is null || !operation.Declares(change))
            {
                return change.Target;
            }
        }

        return null;
    }

    /// <summary>Whether the setting a change targets still holds its before-image (the write didn't take effect).</summary>
    private bool AtBefore(RecordedChange change) => change.Kind switch
    {
        ChangeKind.Registry when change.Before is null => _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!) is { ValueExists: false, Unreadable: false },
        ChangeKind.Registry => WindowsEvaluator.Matches(_reader.ReadRegistry(change.Hive!, change.Path!, change.Name!),
            change.RegistryKind ?? RegistryKind.DWord, change.Before),
        ChangeKind.Service => _reader.ReadService(change.Name!).Start?.ToString(System.Globalization.CultureInfo.InvariantCulture) == change.Before,
        // 0.9: an optional feature (Virtual Machine Platform) still in its before-state after a crash is a change never made, not "something else".
        ChangeKind.Feature => _reader.ReadFeature(change.Name!).ToString() == change.Before,
        ChangeKind.Task => _reader.ReadTask(change.Path!).ToString() == change.Before,
        ChangeKind.TcpGlobal => string.Equals(_reader.ReadTcpGlobal(change.Name!), change.Before, StringComparison.OrdinalIgnoreCase),
        ChangeKind.SystemSetting => string.Equals(_reader.ReadSystemSetting(change.Path!, change.Name!), change.Before, StringComparison.OrdinalIgnoreCase),
        ChangeKind.Appx => _reader.ReadAppxPackages(change.Name!)?.Contains(change.Path!, StringComparer.OrdinalIgnoreCase) == true,
        ChangeKind.PowerSetting => change.Scheme is not null
            && ReadPowerValue(change)?.ToString(System.Globalization.CultureInfo.InvariantCulture) == change.Before,
        ChangeKind.PowerScheme => string.Equals(_reader.ReadPower().ActiveScheme, change.Before, StringComparison.OrdinalIgnoreCase),
        // An empty list is a reading that failed (a PC always has a plan): it never says a plan is gone.
        ChangeKind.PowerSchemeCreated => change.After is not null && PlanAbsent(change.After),
        ChangeKind.AdapterProperty or ChangeKind.AdapterBinding or ChangeKind.AdapterPower =>
            string.Equals(ReadAdapterValue(change), change.Before, StringComparison.OrdinalIgnoreCase),
        ChangeKind.GpuFeature => string.Equals(ReadGpuValue(change), change.Before, StringComparison.OrdinalIgnoreCase),

        // 1.0 P5: the change isn't in effect while the token holds its value from before (whatever else the string holds now).
        ChangeKind.RegistryToken => TokenIs(change, change.TokenBefore),
        _ => false,
    };

    /// <summary>The power plans, or a failure when Windows doesn't answer (the reader then gives no active plan or an empty list): nothing is written, or left unwritten, on such a reading.</summary>
    private PowerReading ReadPowerPlans() => _reader.ReadPower() is { ActiveScheme: not null, Schemes.Count: > 0 } power
        ? power
        : throw new WindowsWriteException("Windows' power plans couldn't be read.", WindowsFailure.Unreadable);

    private bool PlanAbsent(string scheme) => _reader.ReadPower() is { Schemes.Count: > 0 } power && !power.Schemes.Contains(scheme);

    private uint? ReadPowerValue(RecordedChange change) => change.Dc
        ? _reader.ReadPowerSettingDc(change.Scheme!, change.Path!, change.Name!)
        : _reader.ReadPowerSetting(change.Scheme!, change.Path!, change.Name!);

    private bool StillAsWritten(RecordedChange change) => change.Kind switch
    {
        ChangeKind.Registry when change.After is null => _reader.ReadRegistry(change.Hive!, change.Path!, change.Name!) is { ValueExists: false, Unreadable: false },
        ChangeKind.Registry => WindowsEvaluator.Matches(_reader.ReadRegistry(change.Hive!, change.Path!, change.Name!),
            change.WrittenKind ?? change.RegistryKind ?? RegistryKind.DWord, change.After),
        ChangeKind.PowerSetting => change.Scheme is not null
            && ReadPowerValue(change)?.ToString(System.Globalization.CultureInfo.InvariantCulture) == change.After,
        // Recorded the other way round by a revert (the scheme was deleted): still as written while it is absent.
        ChangeKind.PowerSchemeCreated when change.After is null => change.Before is not null && PlanAbsent(change.Before),
        ChangeKind.PowerSchemeCreated => _reader.ReadPower().Schemes.Contains(change.After ?? "")
            && !string.Equals(_reader.ReadPower().ActiveScheme, change.After, StringComparison.OrdinalIgnoreCase),
        ChangeKind.Service => _reader.ReadService(change.Name!).Start?.ToString(System.Globalization.CultureInfo.InvariantCulture) == change.After,
        ChangeKind.Feature => _reader.ReadFeature(change.Name!).ToString() == change.After,
        ChangeKind.Task => _reader.ReadTask(change.Path!).ToString() == change.After,
        ChangeKind.TcpGlobal => string.Equals(_reader.ReadTcpGlobal(change.Name!), change.After, StringComparison.OrdinalIgnoreCase),
        ChangeKind.SystemSetting => string.Equals(_reader.ReadSystemSetting(change.Path!, change.Name!), change.After, StringComparison.OrdinalIgnoreCase),
        // Removed while no package of that name is installed; a revert records it the other way round (After "installed").
        ChangeKind.Appx => (_reader.ReadAppxPackages(change.Name!) is { } apps)
            && (change.After == "removed" ? !apps.Contains(change.Path!, StringComparer.OrdinalIgnoreCase) : apps.Count > 0),
        ChangeKind.PowerScheme => string.Equals(_reader.ReadPower().ActiveScheme, change.After, StringComparison.OrdinalIgnoreCase),
        ChangeKind.AdapterProperty or ChangeKind.AdapterBinding or ChangeKind.AdapterPower =>
            string.Equals(ReadAdapterValue(change), change.After, StringComparison.OrdinalIgnoreCase),
        // 1.0 F3 (F3-04): a change that waits for a restart reads as before until then, and is still Mesura's to undo.
        ChangeKind.GpuFeature => ReadGpuValue(change) is var gpuNow && (string.Equals(gpuNow, change.After, StringComparison.OrdinalIgnoreCase)
            || (change.PendingRestart && gpuNow is not null && string.Equals(gpuNow, change.Before, StringComparison.OrdinalIgnoreCase))),

        // 1.0 P5: in place while the token holds what was written, even if other tokens changed since (only the token is then put back).
        ChangeKind.RegistryToken => TokenIs(change, change.TokenAfter),
        _ => false,
    };

    /// <summary>
    /// 1.0 F3 (F3-05): a change recovery kept <see cref="RecordedChange.LeftForUndo"/> (an AMD Anti-Lag or frame-rate-target write a crash interrupted) is still Mesura's to undo while its switch reads
    /// as before (or can't be read now: the writer reads it again in its own session) and the writer's record is still open. The switch alone can't show whether the settings beside it moved, so
    /// the writer's own undo decides from all of them; a switch that reads a third value was changed by someone else and is left alone, as for any change. Only the undo gate asks this: recovery's
    /// <see cref="Check"/> and the drift model don't.
    /// </summary>
    private bool LeftForUndoOpen(RecordedChange change)
    {
        if (change is not { Kind: ChangeKind.GpuFeature, LeftForUndo: true, Path: { } id })
        {
            return false;
        }

        var now = ReadGpuValue(change);
        return (now is null || string.Equals(now, change.Before, StringComparison.OrdinalIgnoreCase)) && _writer.GpuChangeOpen(id) != false;
    }

    private void Restore(RecordedChange change)
    {
        switch (change.Kind)
        {
            case ChangeKind.Registry when change.Before is null:
                _writer.DeleteRegistry(change.Hive!, change.Path!, change.Name!);
                if (change.KeyCreated)
                {
                    _writer.DeleteRegistryKeyIfEmpty(change.Hive!, change.Path!);
                }

                break;
            case ChangeKind.Registry:
                _writer.SetRegistry(change.Hive!, change.Path!, change.Name!, change.RegistryKind ?? RegistryKind.DWord, change.Before);
                break;
            case ChangeKind.Service when int.TryParse(change.Before, out var start):
                _writer.SetServiceStart(change.Name!, start);
                break;
            case ChangeKind.Feature:
                _writer.SetFeature(change.Name!, change.Before == nameof(FeatureState.Enabled));
                break;
            case ChangeKind.Task when change.Before is nameof(FeatureState.Enabled) or nameof(FeatureState.Disabled):
                _writer.SetTaskEnabled(change.Path!, change.Before == nameof(FeatureState.Enabled));
                break;
            case ChangeKind.TcpGlobal when change.Name is not null && change.Before is not null && TcpGlobalSetting.IsAllowed(change.Name, change.Before):
                _writer.SetTcpGlobal(change.Name, change.Before);
                break;
            case ChangeKind.SystemSetting when change.Path is not null && change.Name is not null && change.Before is not null
                && SystemSetting.IsAllowed(change.Path, change.Name, change.Before):
                _writer.SetSystemSetting(change.Path, change.Name, change.Before);
                break;
            case ChangeKind.Appx when change.Before == "installed" && change.Path is not null && AppxSetting.FamilyOf(change.Path) is { } family:
                _writer.RestoreAppx(family);
                break;
            case ChangeKind.Appx when change.Before == "removed" && change.Path is not null:
                _writer.RemoveAppx(change.Path); // reverting a revert: removed again
                break;
            case ChangeKind.PowerScheme when change.Before is not null:
                _writer.ActivatePowerScheme(change.Before);
                break;
            case ChangeKind.PowerSchemeCreated when change.After is not null:
                if (ReadPowerPlans().Schemes.Contains(change.After))
                {
                    _writer.DeletePowerScheme(change.After); // absent: the install never happened, nothing to undo
                }

                break;
            case ChangeKind.PowerSchemeCreated when change.Before is not null:
                _writer.CreatePowerScheme(change.Before); // reverting the revert that deleted it
                break;
            case ChangeKind.PowerSetting when change.Scheme is not null && uint.TryParse(change.Before, out var value):
                if (change.Dc)
                {
                    _writer.SetSchemeValue(change.Scheme, change.Path!, change.Name!, value, dc: true);
                }
                else
                {
                    _writer.SetPowerSetting(change.Scheme, change.Path!, change.Name!, value);
                }

                break;
            case ChangeKind.AdapterProperty when change.Path is not null && change.Name is not null && change.Before is not null:
                _writer.SetAdapterProperty(change.Path, change.Name, change.Before);
                break;
            case ChangeKind.AdapterBinding when change.Path is not null && change.Name is not null && bool.TryParse(change.Before, out var binding):
                _writer.SetAdapterBinding(change.Path, change.Name, binding);
                break;
            case ChangeKind.AdapterPower when change.Path is not null && bool.TryParse(change.Before, out var power):
                _writer.SetAdapterPower(change.Path, power);
                break;
            case ChangeKind.GpuFeature when change.Path is not null:
                _writer.UndoGpuChange(change.Path); // the GPU writer's own record puts back the switch and what the driver changed beside it
                break;
            case ChangeKind.RegistryToken:
                RestoreToken(change, PlanTokenRestore(change));
                break;
            default:
                throw new InvalidOperationException($"No before-image recorded for {change.Target}.");
        }
    }
}
