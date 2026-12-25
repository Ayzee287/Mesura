using System.Text.Json;
using System.Text.Json.Serialization;
using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>
/// The first line of a run's journal: which run it belongs to and which process wrote it, so an unfinished journal can be told from one whose
/// run is still going (the process is alive) when Mesura starts.
/// </summary>
/// <param name="ProcessStartTicks">The writing process's start time (UTC ticks); with the id it tells a live process from a later one that reuses the id.</param>
public sealed record RunJournalHeader(string Kind, int SchemaVersion, string RunId, string Operation, string StartedUtc, int ProcessId, long ProcessStartTicks)
{
    public const string FileKind = "Mesura.RunJournal";
    public const int CurrentSchema = 1;
}

/// <summary>One change of one operation, kept before the change was made.</summary>
public sealed record RunJournalEntry(string OperationId, string Name, Activation Activation, RecordedChange Change);

/// <summary>
/// One settings file of an app, written before Mesura replaces it (an import or its undo). Like the record it names the file by its port source and holds no path and no value:
/// <paramref name="BeforeSha256"/> is the file as it was (and as its backup is), the written file's own SHA-256 what it becomes.
/// </summary>
public sealed record RunJournalConfig(string PortId, string AppName, WrittenConfigFile File, string BeforeSha256);

/// <summary>The line a settings file is kept in; a build from before it skips the line, as it does a damaged one.</summary>
internal sealed record RunJournalConfigLine(RunJournalConfig Config);

/// <summary>A journal as read back: its header, every whole entry, and whether the last line was cut off (the process died while writing it).</summary>
public sealed record ParsedRunJournal(RunJournalHeader Header, IReadOnlyList<RunJournalEntry> Entries, bool Torn)
{
    /// <summary>The settings files the run was about to replace, once each.</summary>
    public IReadOnlyList<RunJournalConfig> Config { get; init; } = [];
}

/// <summary>What recovering one journal found: changes in place (kept for undo), never made (dropped), and neither (kept, undo decides).</summary>
public sealed record RunJournalFindings(int InPlace, int NotMade, int Other, int AlreadyRecorded)
{
    /// <summary>The apps' settings files the record names: replaced by the run and still so, or not to be told.</summary>
    public int Config { get; init; }
}

/// <summary>
/// The journal of a run in progress (0.8, crash-safe runs): <c>history\&lt;run&gt;\journal.jsonl</c>, one JSON object per line, the header first,
/// then each change before it is made. The run's record replaces it when the run ends. A journal still there when Mesura starts belongs to a run
/// that never finished; <see cref="Recover"/> turns what it holds into an ordinary history record, keeping only what the PC still shows, so Undo
/// in Activity can put it back. Pure: the readings of the PC come in as a function.
/// </summary>
public static class RunJournal
{
    public const string FileName = "journal.jsonl";

    /// <summary>The suffix of the record rebuilt from an interrupted run's journal: <c>&lt;run id&gt;-interrupted</c>.</summary>
    public const string RecoveredSuffix = "-interrupted";

    /// <summary>
    /// The id of the <paramref name="time"/>th record rebuilt for one run (from 1): <c>-interrupted</c>, <c>-interrupted-2</c>, … A setup keeps one run id over all its sittings, so it can be
    /// interrupted more than once, and each interruption's changes need a record of their own to be undone from.
    /// </summary>
    public static string RecoveredId(string runId, int time)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentOutOfRangeException.ThrowIfLessThan(time, 1);
        return time == 1 ? runId + RecoveredSuffix : $"{runId}{RecoveredSuffix}-{time.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>The run a rebuilt record was made from, or <c>null</c> when <paramref name="recordId"/> isn't a rebuilt record's.</summary>
    public static string? RecoveredFrom(string recordId)
    {
        ArgumentNullException.ThrowIfNull(recordId);
        var at = recordId.LastIndexOf(RecoveredSuffix, StringComparison.Ordinal);
        if (at <= 0)
        {
            return null;
        }

        var rest = recordId.AsSpan(at + RecoveredSuffix.Length);
        return rest.IsEmpty || (rest[0] == '-' && int.TryParse(rest[1..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)) ? recordId[..at] : null;
    }

    /// <summary>The run a record belongs to: itself, or for a record rebuilt after an interruption the run it was made from.</summary>
    public static string Family(string recordId) => RecoveredFrom(recordId) ?? recordId;

    public static string HeaderLine(string runId, string operation, string startedUtc, int processId, long processStartTicks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        return JsonSerializer.Serialize(new RunJournalHeader(RunJournalHeader.FileKind, RunJournalHeader.CurrentSchema, runId, operation, startedUtc, processId, processStartTicks),
            RunJournalJsonContext.Default.RunJournalHeader);
    }

    public static string EntryLine(string operationId, string name, Activation activation, RecordedChange change)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(change);
        return JsonSerializer.Serialize(new RunJournalEntry(operationId, name ?? operationId, activation, change), RunJournalJsonContext.Default.RunJournalEntry);
    }

    /// <summary>The line for a settings file that is about to be replaced.</summary>
    public static string ConfigLine(RunJournalConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(new RunJournalConfigLine(config), RunJournalJsonContext.Default.RunJournalConfigLine);
    }

    /// <summary>
    /// Reads a journal back. A last line cut off by a crash is ignored (and reported as torn): every line before it was flushed whole. Returns
    /// <c>null</c> when the header itself can't be read, so the caller keeps the file rather than guessing what it held. A damaged entry line in the
    /// middle is skipped and also reported as torn.
    /// </summary>
    public static ParsedRunJournal? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
        {
            return null;
        }

        RunJournalHeader? header;
        try
        {
            header = JsonSerializer.Deserialize(lines[0], RunJournalJsonContext.Default.RunJournalHeader);
        }
        catch (JsonException)
        {
            return null;
        }

        if (header is null || header.Kind != RunJournalHeader.FileKind || header.SchemaVersion > RunJournalHeader.CurrentSchema || string.IsNullOrWhiteSpace(header.RunId))
        {
            return null;
        }

        var entries = new List<RunJournalEntry>();
        var config = new Dictionary<(string, string), RunJournalConfig>();
        var torn = false;
        foreach (var line in lines.Skip(1))
        {
            try
            {
                if (JsonSerializer.Deserialize(line, RunJournalJsonContext.Default.RunJournalEntry) is { OperationId.Length: > 0, Change: { Target: not null } } entry)
                {
                    entries.Add(entry);
                    continue;
                }

                if (JsonSerializer.Deserialize(line, RunJournalJsonContext.Default.RunJournalConfigLine) is
                    { Config: { PortId.Length: > 0, BeforeSha256.Length: > 0, File: { SourceId.Length: > 0, BackupName.Length: > 0, Sha256.Length: > 0 } } file })
                {
                    config[(file.PortId, file.File.SourceId)] = file;
                    continue;
                }
            }
            catch (JsonException)
            {
            }

            torn = true;
        }

        return new ParsedRunJournal(header, entries, torn) { Config = [.. config.Values] };
    }

    /// <summary>The detail of an app whose settings file was replaced and Mesura stopped before it could look at the result.</summary>
    public const string ConfigUnknownNote = "Mesura stopped after it had started writing these settings and before it could check them, so whether all of them are in place isn't known. The file from before is kept.";

    /// <summary>1.0 F3 (F3-05): the step detail's words for a change kept with <see cref="RecordedChange.LeftForUndo"/>.</summary>
    public const string LeftForUndoNote = "Undo reads all of it in a new session and puts back what differs.";

    /// <summary>
    /// The history record for an interrupted run: every journaled change that isn't already in the run's own record (<paramref name="existing"/>: a
    /// crash can come after the record was written and before the journal was removed), read against the PC now through <paramref name="check"/>.
    /// A change that is back at (or never left) its before-image is dropped: there is nothing to undo. One in place is kept, and so is one that is
    /// neither (changed since, or unreadable), because only undo, with a fresh reading, may decide to leave it. Returns <c>null</c> when nothing is
    /// left to undo; the findings say what was found either way.
    /// <para>
    /// 1.0 F3 (F3-05): <paramref name="leftForUndo"/> names the changes whose before-image reading covers less than the change can move (an AMD Anti-Lag or frame-rate-target change whose writer
    /// record still says Written). Such a change reading as before is not dropped: it is kept marked <see cref="RecordedChange.LeftForUndo"/> (counted with <see cref="RunJournalFindings.Other"/>),
    /// so Undo can reach the writer's own undo, which reads all of it. Only an interrupted apply is asked; an interrupted undo's changes are recovered as before.
    /// </para>
    /// <para>
    /// <paramref name="checkConfig"/> says the same of an app's settings file the run was about to replace. What is kept is never called applied: the run ended before its own check, and of an
    /// app with two files perhaps only one was written.
    /// </para>
    /// </summary>
    public static SetupRun? Recover(ParsedRunJournal journal, Func<RecordedChange, ChangeState> check, SetupRun? existing, string recoveredUtc, out RunJournalFindings findings,
        Func<RecordedChange, bool>? leftForUndo = null, Func<RunJournalConfig, ChangeState>? checkConfig = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(check);
        // A record that ended before this journal began holds an earlier sitting of the same run. The same change in it was made then, put back since and made again: it isn't "already recorded".
        if (existing is not null && string.CompareOrdinal(existing.FinishedUtc, journal.Header.StartedUtc) < 0)
        {
            existing = null;
        }

        // The same holds for one change of a record that spans several sittings: made before this journal began, it can be the equal of a journaled one but not the same. A journal has no such time.
        var recorded = existing?.WindowsSteps.SelectMany(s => s.Changes.Where(c => c.WrittenUtc is null || string.CompareOrdinal(c.WrittenUtc, journal.Header.StartedUtc) >= 0)
            .Select(c => (s.OperationId, c with { WrittenUtc = null }))).ToHashSet() ?? [];
        var revert = journal.Header.Operation is "windows-revert" or "undo" or "config-restore";

        // Only an interrupted apply keeps a change left for undo: an interrupted undo's change reading as before was never put back, and the original run's record still holds its undo.
        var marks = revert ? null : leftForUndo;
        int inPlace = 0, notMade = 0, other = 0, already = 0;
        var kept = new List<(RunJournalEntry Entry, ChangeState State)>();
        foreach (var entry in journal.Entries.Distinct())
        {
            if (recorded.Contains((entry.OperationId, entry.Change)))
            {
                already++;
                continue;
            }

            var state = check(entry.Change);
            switch (state)
            {
                case ChangeState.NotMade when marks?.Invoke(entry.Change) == true:
                    other++;
                    kept.Add((entry with { Change = entry.Change with { LeftForUndo = true } }, ChangeState.Other));
                    break;
                case ChangeState.NotMade:
                    notMade++;
                    break;
                case ChangeState.InPlace:
                    inPlace++;
                    kept.Add((entry, state));
                    break;
                default:
                    other++;
                    kept.Add((entry, state));
                    break;
            }
        }

        // An app's settings files the run's own record doesn't name (its backup and what it wrote) and that aren't as they were before the run.
        var config = journal.Config
            .Where(f => existing?.Config.Any(c => c.PortId.Equals(f.PortId, StringComparison.OrdinalIgnoreCase) && c.Written.Contains(f.File)) != true)
            .Where(f => (checkConfig?.Invoke(f) ?? ChangeState.Other) != ChangeState.NotMade)
            .GroupBy(f => f.PortId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ConfigImportOutcome(g.Key, g.First().AppName, ConfigImportStatus.Failed, [], [], [], [.. g.Select(f => f.File)], $"{g.First().AppName}: {ConfigUnknownNote}"))
            .ToList();
        findings = new RunJournalFindings(inPlace, notMade, other, already) { Config = config.Sum(c => c.Written.Count) };
        if (kept.Count == 0 && config.Count == 0)
        {
            return null;
        }

        var steps = kept
            .GroupBy(k => k.Entry.OperationId, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First().Entry;
                var found = g.Count(k => k.State == ChangeState.InPlace);
                var left = g.Count(k => k.Entry.Change.LeftForUndo);
                var detail = $"Interrupted: Mesura stopped before this {(revert ? "undo" : "run")} finished. {found} of {g.Count()} change(s) were found in place"
                    + (found + left < g.Count() ? "; the others hold another value now or couldn't be read, and undo leaves them alone unless they still hold the value written" : "")
                    + "."
                    + (left > 0 ? $" {left} GPU change(s) read as before at the switch, but the writer's record says the write may have moved the settings beside it; {LeftForUndoNote}" : "");
                return new WindowsOpOutcome(first.OperationId, first.Name, revert ? WindowsOpStatus.Reverted : WindowsOpStatus.Applied, detail, first.Activation,
                    [.. g.Select(k => k.Entry.Change)]);
            })
            .ToList();

        var header = journal.Header;
        var operation = steps.Count > 0 ? !revert ? "windows-apply" : config.Count > 0 ? "undo" : "windows-revert" : revert ? "config-restore" : "config-import";
        return SetupRun.Create(header.RunId + RecoveredSuffix, operation, null, header.StartedUtc, recoveredUtc, [], config, steps)
            with { Interrupted = true };
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(RunJournalHeader))]
[JsonSerializable(typeof(RunJournalEntry))]
[JsonSerializable(typeof(RunJournalConfigLine))]
internal sealed partial class RunJournalJsonContext : JsonSerializerContext;
