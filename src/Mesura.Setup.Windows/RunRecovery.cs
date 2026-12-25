using System.Diagnostics;
using Mesura.Core.Config;
using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.Setup.Windows;

/// <summary>One interrupted run found and turned into a history record (or found to have nothing left to undo).</summary>
/// <param name="Record">The rebuilt record, or <c>null</c> when every change it began was found not made (nothing to undo).</param>
/// <param name="Vendor">1.0 F0 (F0-05): what was done with the NVIDIA and AMD writer records of the GPU changes found never made.</param>
public sealed record RecoveredRun(string RunId, string Operation, SetupRun? Record, RunJournalFindings Findings, bool Torn, IReadOnlyList<VendorSettlement>? Vendor = null)
{
    /// <summary>The writer records recovery settled to NotWritten.</summary>
    public int VendorSettled => Vendor?.Count(v => v.Outcome == VendorSettlementOutcome.Settled) ?? 0;
}

/// <summary>What one recovery pass did: runs recovered, journals still in use by a live run, and journals it couldn't handle (kept as they are).</summary>
/// <param name="Deferred">
/// 1.0 F0 (F0-03): why the pass didn't run at all, when another Mesura change held the write lock: nothing was read or written, every journal is kept, and the next pass looks again.
/// </param>
public sealed record RecoveryReport(IReadOnlyList<RecoveredRun> Recovered, IReadOnlyList<string> StillRunning, IReadOnlyList<string> Problems, string? Deferred = null)
{
    public static readonly RecoveryReport None = new([], [], []);

    /// <summary>Runs recovered with something left to undo.</summary>
    public IReadOnlyList<RecoveredRun> WithChanges => [.. Recovered.Where(r => r.Record is not null)];
}

/// <summary>
/// Finds runs that started changing the PC and never finished (0.8): a journal still in the history whose process is gone. For each one it reads
/// the PC first, then decides: changes still in place (or that can't be told) go into an ordinary history record, marked interrupted, so Undo in
/// Activity can put them back; changes back at their before-image are dropped. Nothing on the PC is changed here, and nothing is reverted on the
/// user's behalf. A journal is removed only after its record is written; one that can't be read or written is kept and reported, so a failure
/// never loses the information. Running it again finds nothing new: it is safe to repeat.
/// </summary>
public static class RunRecovery
{
    /// <summary>
    /// 1.0 F0 (F0-03): the same, under the machine-wide write lock, so recovery never reads a run's changes while another Mesura process is making or undoing them. When another change
    /// holds the lock, nothing is read or written and the report says it was deferred; the journals stay for the next pass.
    /// </summary>
    public static RecoveryReport Recover(SetupStore store, Func<RecordedChange, ChangeState> check, Func<int, long, bool> isAlive, Func<DateTimeOffset> clock, SystemWriteLock writeLock,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(writeLock);
        using var lease = writeLock.TryAcquire("recovery");
        return lease.Acquired
            ? Recover(store, check, isAlive, clock, locate)
            : new RecoveryReport([], [], [], $"Unfinished runs weren't looked for: {lease.Note ?? "another Mesura change is running"}. They are looked for again next time.");
    }

    /// <param name="check">Where a recorded change stands now (<see cref="WindowsConfigurator.Check"/>), read with a fresh reader.</param>
    /// <param name="isAlive">Whether the process that wrote a journal is still running (id, start ticks); <see cref="ProcessIsAlive"/> outside tests.</param>
    /// <param name="locate">Where each app's settings files are; the real places unless a test passes temporary ones. They are only read.</param>
    public static RecoveryReport Recover(SetupStore store, Func<RecordedChange, ChangeState> check, Func<int, long, bool> isAlive, Func<DateTimeOffset> clock,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(isAlive);
        ArgumentNullException.ThrowIfNull(clock);

        IReadOnlyList<StoredRunJournal> journals;
        try
        {
            journals = store.ReadJournals();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new RecoveryReport([], [], [$"The history couldn't be searched for unfinished runs: {e.Message}"]);
        }

        var recovered = new List<RecoveredRun>();
        var running = new List<string>();
        var problems = new List<string>();
        foreach (var stored in journals)
        {
            RecoverOne(store, stored, check, isAlive, clock, locate, recovered, running, problems);
        }

        return new RecoveryReport(recovered, running, problems);
    }

    /// <summary>
    /// The same for one run that is about to go on (2026-12-25): a setup keeps one run id over its sittings, and the record of the next sitting would remove the journal of the one before. So what
    /// an earlier sitting changed and nobody recorded yet, because it died or its record couldn't be written, becomes a record first.
    /// </summary>
    /// <returns>Why the run must not go on, or <c>null</c>: nothing of an earlier sitting is only in the journal any more.</returns>
    public static string? BeforeContinuing(SetupStore store, string runId, Func<RecordedChange, ChangeState> check, Func<DateTimeOffset> clock,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(clock);
        try
        {
            if (store.ReadJournal(runId) is not { } text)
            {
                return null;
            }

            // A journal of this very process is from a sitting that ended: a process runs one sitting at a time.
            var running = new List<string>();
            var problems = new List<string>();
            RecoverOne(store, new StoredRunJournal(runId, text), check, (id, start) => id != Environment.ProcessId && ProcessIsAlive(id, start), clock, locate, [], running, problems);
            return running.Count > 0 ? $"Another Mesura is running {runId} now." : problems.FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"What an earlier sitting of {runId} changed couldn't be read, so nothing more was changed: {e.Message}";
        }
    }

    private static void RecoverOne(SetupStore store, StoredRunJournal stored, Func<RecordedChange, ChangeState> check, Func<int, long, bool> isAlive, Func<DateTimeOffset> clock,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate, List<RecoveredRun> recovered, List<string> running, List<string> problems)
    {
        try
        {
            if (RunJournal.Parse(stored.Text) is not { } journal)
            {
                if (stored.Text.Trim().Length == 0 || !stored.Text.Contains('\n', StringComparison.Ordinal))
                {
                    // Created, then the process died before or while writing its first line (the header). An entry is appended only after
                    // the whole header line, and a change is made only after its entry: nothing was changed, so there is nothing to keep.
                    store.DeleteJournal(stored.RunId);
                }
                else
                {
                    problems.Add($"The journal of run {stored.RunId} can't be read; it is kept in its history folder.");
                }

                return;
            }

            if (isAlive(journal.Header.ProcessId, journal.Header.ProcessStartTicks))
            {
                running.Add(stored.RunId);
                return;
            }

            SetupRun? existing = null;
            if (store.ReadRunRecord(stored.RunId) is { } json)
            {
                try
                {
                    existing = SetupRun.FromJson(json);
                }
                catch (FormatException)
                {
                    existing = null; // a damaged record: everything the journal holds is recovered beside it
                }
            }

            // 1.0 F0 (F0-05): what the engine's fresh reading found for each change, so the writer records of GPU changes never made can be settled below.
            var safe = SafeCheck(check);
            var states = new List<(RecordedChange Change, ChangeState State)>();
            var now = clock();
            // Never at or before the start of the sitting it ends: with a PC clock that is behind, the next sitting would otherwise start at the same moment again (RunClock).
            var stamp = SetupRun.Stamp(RunClock.Time(journal.Header.StartedUtc) is { } began && now <= began ? began.AddMilliseconds(1) : now);
            var record = RunJournal.Recover(journal, c =>
            {
                var state = safe(c);
                states.Add((c, state));
                return state;
            }, existing, stamp, out var findings, c => LeftForUndo(store, c, stamp),
                f => ConfigService.Check(f, store.ReadBackupBytes(stored.RunId, f.File.BackupName), locate));
            if (record is not null)
            {
                var (id, held) = RecordIdFor(store, stored.RunId, record);
                record = record with { Id = id };
                if (!held)
                {
                    store.WriteRunRecord(record.Id, record.ToJson());
                }
            }

            // After the run's record and before the journal goes: a failure here keeps the journal, and the next pass reads again and settles what is still Written (settling is idempotent).
            var vendor = SettleVendorRecords(store, states, stamp);
            RemoveUnfinished(journal.Config, locate);
            store.DeleteJournal(stored.RunId);
            recovered.Add(new RecoveredRun(stored.RunId, journal.Header.Operation, record, findings, journal.Torn, vendor));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            problems.Add($"The unfinished run {stored.RunId} couldn't be recovered: {e.Message} Its journal is kept, and Mesura tries again next time.");
        }
    }

    /// <summary>The new files the run had written beside the apps' own and hadn't moved into place yet. Where an app keeps its files comes from the catalog, never from the journal, which the user can write.</summary>
    private static void RemoveUnfinished(IEnumerable<RunJournalConfig> files, Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate)
    {
        foreach (var file in files)
        {
            if (ConfigCatalog.ById(file.PortId) is { } port && (locate ?? ConfigLocator.Locate)(port).FirstOrDefault(f => f.SourceId == file.File.SourceId) is { } there)
            {
                SetupStore.RemoveUnfinishedAppConfig(there.Path);
            }
        }
    }

    /// <summary>
    /// Where an interruption's record goes: the first id of the run that is free, or that already holds this same interruption (Mesura ended after writing it and before removing the journal). A
    /// setup keeps one run id over its sittings; until 2026-12-25 a second interruption was written over the first one's record, and with it went the values its changes had before. So a record
    /// that is there is never written again: it is this interruption's only when it began at the same time and holds all of its changes and files, and then it already says everything.
    /// </summary>
    private static (string Id, bool Held) RecordIdFor(SetupStore store, string runId, SetupRun record)
    {
        for (var time = 1; ; time++)
        {
            var id = RunJournal.RecoveredId(runId, time);
            if (store.ReadRunRecord(id) is not { } json)
            {
                return (id, false);
            }

            try
            {
                if (SetupRun.FromJson(json) is var there && there.StartedUtc == record.StartedUtc && Holds(there, record))
                {
                    return (id, true);
                }
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                // kept as it is (damaged or empty); the next id is tried
            }
        }
    }

    private static bool Holds(SetupRun there, SetupRun record)
    {
        var changes = there.WindowsSteps.SelectMany(s => s.Changes.Select(c => (s.OperationId, c))).ToHashSet();
        var files = there.Config.SelectMany(c => c.Written.Select(w => (c.PortId, w))).ToHashSet();
        return record.WindowsSteps.All(s => s.Changes.All(c => changes.Contains((s.OperationId, c)))) && record.Config.All(c => c.Written.All(w => files.Contains((c.PortId, w))));
    }

    /// <summary>
    /// 1.0 F0 (F0-05; P7 D5): the NVIDIA or AMD writer's own record of each GPU change the fresh reading found never made (<see cref="ChangeState.NotMade"/>), settled from Written to NotWritten
    /// by <see cref="RecoverySettlement"/>. Only that change: one in place or that couldn't be read stays in the run's record for undo, and its writer record is not touched. Nothing is written to
    /// a driver; only the record file, and only when it changes.
    /// </summary>
    private static IReadOnlyList<VendorSettlement> SettleVendorRecords(SetupStore store, IEnumerable<(RecordedChange Change, ChangeState State)> states, string stamp)
    {
        var results = new List<VendorSettlement>();
        foreach (var (change, _) in states.Where(s => s.State == ChangeState.NotMade && s.Change.Kind == ChangeKind.GpuFeature).DistinctBy(s => s.Change.Path, StringComparer.Ordinal))
        {
            var id = change.Path ?? string.Empty;
            var json = !GpuChangeId.IsValid(id) ? null : RecoverySettlement.IsNvidia(id) ? store.ReadNvidiaChange(id) : store.ReadGpuChange(id);
            var settlement = RecoverySettlement.Settle(change, json, stamp);
            if (settlement is { Outcome: VendorSettlementOutcome.Settled, Json: { } settled })
            {
                if (RecoverySettlement.IsNvidia(id))
                {
                    store.WriteNvidiaChange(id, settled);
                }
                else
                {
                    store.WriteGpuChange(id, settled);
                }
            }

            results.Add(settlement with { Json = null });
        }

        return results;
    }

    /// <summary>
    /// 1.0 F3 (F3-05): whether a never-made GPU change is one the writer's record leaves for undo (<see cref="VendorSettlementOutcome.LeftForUndo"/>: an AMD Anti-Lag or frame-rate-target record still
    /// Written, for the same setting as the journal entry). The same pure decision <see cref="SettleVendorRecords"/> makes; here it keeps the change in the interrupted run's record, marked, so the
    /// window's Undo reaches the writer's own undo. Only the record is read; nothing is written and no driver is touched.
    /// </summary>
    private static bool LeftForUndo(SetupStore store, RecordedChange change, string stamp) =>
        change.Kind == ChangeKind.GpuFeature && change.Path is { } id && GpuChangeId.IsValid(id) && !RecoverySettlement.IsNvidia(id)
        && RecoverySettlement.Settle(change, store.ReadGpuChange(id), stamp).Outcome == VendorSettlementOutcome.LeftForUndo;

    /// <summary>
    /// A check that never throws: a reading that fails in an unexpected way counts as "can't tell", so the change is kept for undo, which reads again.
    /// The journal is a user-writable file: an entry it can't make sense of must not stop the others from being recovered.
    /// </summary>
    private static Func<RecordedChange, ChangeState> SafeCheck(Func<RecordedChange, ChangeState> check) => change =>
    {
        try
        {
            return check(change);
        }
#pragma warning disable CA1031 // Deliberately broad: see the summary.
        catch (Exception)
#pragma warning restore CA1031
        {
            return ChangeState.Other;
        }
    };

    /// <summary>
    /// Whether the process that wrote a journal is still running: the same id <b>and</b> the same start time (a later process can reuse the id). When
    /// the start time can't be read (another account's elevated process), a Mesura process with that id counts as running, anything else as gone.
    /// </summary>
    public static bool ProcessIsAlive(int processId, long startTicks)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return false; // no such process
        }

        using (process)
        {
            try
            {
                if (process.HasExited)
                {
                    return false;
                }

                return Math.Abs(process.StartTime.ToUniversalTime().Ticks - startTicks) < TimeSpan.TicksPerSecond;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                try
                {
                    return process.ProcessName.StartsWith("Mesura", StringComparison.OrdinalIgnoreCase);
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }
    }
}
