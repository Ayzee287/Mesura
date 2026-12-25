using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Mesura.Core.Config;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Setup.Windows.Config;

/// <summary>What an export produced for one app: the captured bundle and the preview of included/absent/excluded items.</summary>
public sealed record AppExport(ConfigPortDefinition Port, IReadOnlyList<LocatedConfigFile> Files, AppConfigBundle Bundle);

/// <summary>The whole export: the portable bundle file text and the per-app detail for display.</summary>
public sealed record ExportResult(string BundleJson, IReadOnlyList<AppExport> Apps);

/// <summary>
/// Runs configuration export and import against this machine's real files: it locates each app's files
/// (<see cref="ConfigLocator"/>), reads them, applies the pure <see cref="ConfigEngine"/>, and — for import — writes
/// the edited files back through <see cref="SetupStore"/>, which backs each one up first. It carries no setting
/// knowledge of its own; the allowlists live in <see cref="ConfigCatalog"/>.
/// </summary>
public static class ConfigService
{
    private static IConfigDocument MakeDocument(Format format, string text) => format switch
    {
        Format.Vdf => new VdfConfigDocument(text),
        Format.Json => new JsonConfigDocument(text),
        Format.Prefs => new PrefsConfigDocument(text),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown config format."),
    };

    /// <summary>Reads the allowlisted settings of each port into one portable bundle file (read-only).</summary>
    /// <param name="createdUtc">The time stamp to stamp into the bundle (the caller supplies the clock).</param>
    public static ExportResult Export(IEnumerable<ConfigPortDefinition> ports, string createdUtc)
    {
        ArgumentNullException.ThrowIfNull(ports);
        var apps = new List<AppExport>();
        foreach (var port in ports)
        {
            var files = ConfigLocator.Locate(port);
            var bySource = files.ToDictionary(f => f.SourceId, StringComparer.Ordinal);
            var cache = new Dictionary<string, IConfigDocument?>(StringComparer.Ordinal);

            IConfigDocument? DocumentFor(string sourceId)
            {
                if (cache.TryGetValue(sourceId, out var cached))
                {
                    return cached;
                }

                IConfigDocument? doc = null;
                if (bySource.TryGetValue(sourceId, out var file) && file.Exists)
                {
                    try
                    {
                        doc = MakeDocument(file.Format, File.ReadAllText(file.Path));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException)
                    {
                        doc = null; // unreadable or malformed: its settings report as not present, never a crash
                    }
                }

                cache[sourceId] = doc;
                return doc;
            }

            apps.Add(new AppExport(port, files, ConfigEngine.Export(port, DocumentFor)));
        }

        var json = ConfigBundleFile.Save(apps.Select(a => a.Bundle), createdUtc);
        return new ExportResult(json, apps);
    }

    /// <summary>
    /// The desktop processes that can write a port's files; an import or an undo skips the port while any of them runs. Discord's Stable, PTB and Canary each keep their own
    /// Discord settings (Mesura writes Stable's), but share one Vencord folder: Vencord's data folder is the one beside the running Discord's own, <c>%APPDATA%\Vencord</c>.
    /// </summary>
    public static IReadOnlyList<string> ProcessNames(string portId) => portId switch
    {
        "vencord" => ["Discord", "DiscordPTB", "DiscordCanary"],
        "discord" => ["Discord"],
        "spotify" => ["Spotify"],
        _ => [portId],
    };

    /// <summary>Whether any process that can write this port's files runs now. Asked before a write and again after it: what an app does to its file later isn't watched.</summary>
    private static bool AppRuns(string portId, Func<string, bool> isRunning) => ProcessNames(portId).Any(isRunning);

    /// <summary>Whether a file still holds exactly these bytes; one that can't be read isn't known to.</summary>
    private static bool Holds(string path, string sha256)
    {
        try
        {
            return string.Equals(Fingerprint(File.ReadAllBytes(path)), sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Applies a bundle's settings for each port to this machine's files. With <paramref name="store"/> null it is a
    /// preview: nothing is written and the outcome reports what would be applied. Otherwise a port is skipped while its
    /// app runs (the app would overwrite the change on exit), and only files whose text actually changes are replaced,
    /// each backed up first under <paramref name="runId"/> — so re-running an import writes nothing.
    /// After the write the app is looked for again and the values are read back: <see cref="ConfigImportStatus.Applied"/> is
    /// only what both confirmed. Otherwise <see cref="ConfigImportOutcome.Written"/> still names the backups, so Undo works.
    /// </summary>
    /// <param name="locate">Finds a port's files; tests pass temporary ones. Defaults to <see cref="ConfigLocator.Locate"/>.</param>
    /// <param name="isRunning">Whether a process runs; tests pass a stand-in. Defaults to <see cref="IsRunning"/>.</param>
    /// <param name="journal">
    /// The run's journal: each file is kept in it before it is replaced, so an import that is cut short can still be found and undone. A run that does more than import passes its own
    /// (a run has one journal); without one the import keeps its own.
    /// </param>
    public static IReadOnlyList<ConfigImportOutcome> Import(
        ConfigBundleFile bundleFile,
        IEnumerable<ConfigPortDefinition> ports,
        SetupStore? store,
        string? runId,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null,
        Func<string, bool>? isRunning = null,
        RunJournalFile? journal = null)
    {
        ArgumentNullException.ThrowIfNull(bundleFile);
        ArgumentNullException.ThrowIfNull(ports);
        if (store is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(runId);
            journal ??= new RunJournalFile(store, runId, "config-import", DateTimeOffset.UtcNow);
        }

        var outcomes = new List<ConfigImportOutcome>();
        foreach (var port in ports)
        {
            var bundle = bundleFile.ForApp(port.Id);
            if (bundle is not null)
            {
                outcomes.Add(ImportOne(port, bundle, store, runId, locate ?? ConfigLocator.Locate, isRunning ?? IsRunning, journal));
            }
        }

        return outcomes;
    }

    private static ConfigImportOutcome ImportOne(
        ConfigPortDefinition port,
        AppConfigBundle bundle,
        SetupStore? store,
        string? runId,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>> locate,
        Func<string, bool> isRunning,
        RunJournalFile? journal)
    {
        ConfigImportOutcome Outcome(ConfigImportStatus status, ConfigApplyResult? result, IReadOnlyList<WrittenConfigFile> written, string detail = "") =>
            new(port.Id, port.AppName, status, result?.Applied ?? [], result?.SkippedNotApplicable ?? [],
                result?.SkippedUnavailable ?? [], written, detail);

        if (store is not null && AppRuns(port.Id, isRunning))
        {
            return Outcome(ConfigImportStatus.SkippedAppRunning, null, [], $"{port.AppName} is running; close it and re-run.");
        }

        var located = locate(port);
        var files = located.ToDictionary(f => f.SourceId, StringComparer.Ordinal);
        var docs = new Dictionary<string, (LocatedConfigFile File, byte[] Read, string Baseline, IConfigDocument Doc)>(StringComparer.Ordinal);
        var unreadable = new List<string>();

        IConfigDocument? DocumentFor(string sourceId)
        {
            if (docs.TryGetValue(sourceId, out var open))
            {
                return open.Doc;
            }

            if (!files.TryGetValue(sourceId, out var file) || !file.Exists)
            {
                return null; // destination file absent: those settings are skipped, not forced
            }

            try
            {
                var read = File.ReadAllBytes(file.Path);
                var doc = MakeDocument(file.Format, Text(read));
                // The baseline is the still-unedited document's own output, so a difference later means a value
                // changed, not merely that the app formats its file differently from how this document writes it.
                docs[sourceId] = (file, read, doc.ToText(), doc);
                return doc;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException)
            {
                // The file is there but can't be read or parsed: a real failure, not "the app hasn't created it yet".
                unreadable.Add($"the {sourceId} file couldn't be read ({e.Message})");
                return null;
            }
        }

        // Steam account settings wait until that account's localconfig.vdf exists (it has signed in once).
        var accountReady = port.Id != "steam" || located.Any(f => f.SourceId == "account" && f.Exists);
        ConfigApplyResult result;
        try
        {
            result = ConfigEngine.Import(port, DocumentFor, bundle, scope => scope != ConfigScope.Account || accountReady);
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or ArgumentException)
        {
            // A value in the bundle the file format can't take (a hand-edited bundle): nothing is written for this app.
            return Outcome(ConfigImportStatus.Failed, null, [], $"A value in the settings file can't be written: {e.Message}; nothing was written for {port.AppName}.");
        }

        if (unreadable.Count > 0)
        {
            // Nothing is written for this app when one of its files can't be read, so it is never half-imported.
            return Outcome(ConfigImportStatus.Failed, result with { Applied = [], SkippedUnavailable = [] }, [],
                $"{string.Join("; ", unreadable)}; nothing was written for {port.AppName}.");
        }

        // Only files where a value changed are written: a re-run, or a file already holding every value, is left alone.
        var changed = docs.Where(d => d.Value.Doc.ToText() != d.Value.Baseline).ToList();
        if (changed.Count == 0)
        {
            return Outcome(ConfigImportStatus.Unchanged, result, []);
        }

        if (store is null)
        {
            return Outcome(ConfigImportStatus.Applied, result, [.. changed.Select(d => new WrittenConfigFile(d.Key, ""))], "Preview: nothing written.");
        }

        var written = new List<WrittenConfigFile>();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (sourceId, (file, read, _, doc)) in changed)
        {
            var backupName = $"{port.Id}-{sourceId}{Path.GetExtension(file.Path)}";
            try
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(doc.ToText());
                var entry = new WrittenConfigFile(sourceId, backupName, Fingerprint(bytes));
                journal!.Replacing(new RunJournalConfig(port.Id, port.AppName, entry, Fingerprint(read)));
                store.ReplaceAppConfig(file.Path, bytes, runId!, backupName, expected: read);
                contents[sourceId] = bytes;
                written.Add(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // All or nothing per app (0.7): a file already replaced goes back from its backup, so a failure on the second file never leaves the app half set up.
                var putBack = new List<string>();
                var stuck = new List<string>();
                foreach (var done in written)
                {
                    var original = changed.First(c => c.Key == done.SourceId).Value.File.Path;
                    try
                    {
                        // Only a file that is still what Mesura wrote a moment ago goes back: one the app has saved since is the app's.
                        store.ReplaceAppConfig(original, store.ReadBackupBytes(runId!, done.BackupName) ?? throw new IOException("its backup is missing"), runId!, done.BackupName + ".rollback",
                            expected: contents[done.SourceId], keepEarlier: false);
                        putBack.Add(done.SourceId);
                    }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                    {
                        stuck.Add($"{done.SourceId} ({again.Message})");
                    }
                }

                var tail = stuck.Count == 0
                    ? putBack.Count == 0 ? "" : $" The {string.Join(" and ", putBack)} file was put back as it was."
                    : $" Putting back the {string.Join(", ", stuck)} file failed: it stays as it is now, its earlier copy is in this run's backups.";
                return Outcome(ConfigImportStatus.Failed, result with { Applied = [], SkippedUnavailable = [] }, [.. written.Where(w => stuck.Any(s => s.StartsWith(w.SourceId, StringComparison.Ordinal)))],
                    $"Writing the {sourceId} file failed: {e.Message}.{tail}");
            }
        }

        // A write without an error isn't a setting in place (S-06): look for the app again, then read the values back.
        if (AppRuns(port.Id, isRunning))
        {
            return Outcome(ConfigImportStatus.SkippedAppRunning, result with { Applied = [] }, written,
                $"{port.AppName} started while its settings were being written and can write its old ones back when it closes, so they aren't confirmed; close it and re-run.");
        }

        if (written.All(w => Holds(files[w.SourceId].Path, w.Sha256!)))
        {
            return Outcome(ConfigImportStatus.Applied, result, written);
        }

        // Something saved a file since. It counts only when the values are still in it: the same import, asked again without writing, would then change nothing.
        var now = ImportOne(port, bundle, null, null, locate, isRunning, null);
        return now.Status == ConfigImportStatus.Unchanged && now.DestinationMissing.Count <= result.SkippedUnavailable.Count && now.WaitingOnScope.Count <= result.SkippedNotApplicable.Count
            ? Outcome(ConfigImportStatus.Applied, result, written, $"{port.AppName}'s file was saved again right after the import; the imported settings are in it.")
            : Outcome(ConfigImportStatus.Failed, result with { Applied = [] }, written,
                $"{port.AppName}'s settings aren't what was written: something changed the file right after the import{(now.Applied.Count > 0 ? $" (missing now: {string.Join(", ", now.Applied)})" : "")}. {now.Detail}".TrimEnd());
    }

    /// <summary>A settings file's text, read as <see cref="File.ReadAllText(string)"/> reads it (a byte order mark is not part of it).</summary>
    private static string Text(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Puts back the files an import replaced, from that run's backups (the undo of a config import). A file is put
    /// back only while it is still exactly what the run wrote (its recorded fingerprint): one the app or the user has
    /// changed since, one now resolving to another file (another Steam account's), or one from a record too old to have
    /// a fingerprint is left as it is (<see cref="ConfigImportStatus.ChangedSince"/>, also when another of the app's
    /// files was put back: then its <see cref="ConfigImportOutcome.Written"/> names those), so later changes are never lost.
    /// Each file is itself backed up under <paramref name="runId"/> before it is replaced, so a restore can be undone
    /// the same way. The app is skipped while it runs; a file already equal to its backup is left alone. As after an import, the
    /// app is looked for again and the files are read back before anything is said to be restored.
    /// </summary>
    /// <param name="importRunId">The config import (or profile) run whose backups are restored.</param>
    /// <param name="written">That run's written files for this port (<see cref="ConfigImportOutcome.Written"/>).</param>
    /// <param name="journal">The undo's journal, as for <see cref="Import"/>.</param>
    public static ConfigImportOutcome RestoreBackups(
        ConfigPortDefinition port,
        string importRunId,
        IReadOnlyList<WrittenConfigFile> written,
        SetupStore store,
        string runId,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null,
        Func<string, bool>? isRunning = null,
        RunJournalFile? journal = null)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(store);
        journal ??= new RunJournalFile(store, runId, "config-restore", DateTimeOffset.UtcNow);
        ConfigImportOutcome Outcome(ConfigImportStatus status, IReadOnlyList<WrittenConfigFile> files, string detail = "") =>
            new(port.Id, port.AppName, status, [], [], [], files, detail);

        var running = isRunning ?? IsRunning;
        if (AppRuns(port.Id, running))
        {
            return Outcome(ConfigImportStatus.SkippedAppRunning, [], $"{port.AppName} is running; close it and try again.");
        }

        var files = (locate ?? ConfigLocator.Locate)(port).ToDictionary(f => f.SourceId, StringComparer.Ordinal);
        var plan = new List<(LocatedConfigFile File, byte[] Current, byte[] Content, string BackupName)>();
        var changedSince = new List<string>();
        foreach (var w in written)
        {
            byte[]? backup;
            byte[] current;
            try
            {
                backup = store.ReadBackupBytes(importRunId, w.BackupName);
                if (backup is null)
                {
                    return Outcome(ConfigImportStatus.Failed, [], $"The backup of the {w.SourceId} file from {importRunId} is missing; nothing was restored.");
                }

                if (!files.TryGetValue(w.SourceId, out var located) || !located.Exists)
                {
                    return Outcome(ConfigImportStatus.Failed, [], $"{port.AppName}'s {w.SourceId} file isn't on this PC any more; nothing was restored.");
                }

                current = File.ReadAllBytes(located.Path);
                // A backup the format cannot read (cut short, emptied, overwritten) is never put over a working file: the import only ever backed up a file it had parsed.
                _ = MakeDocument(located.Format, Text(backup));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Outcome(ConfigImportStatus.Failed, [], $"The {w.SourceId} file or its backup couldn't be read ({e.Message}); nothing was restored.");
            }
            catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or ArgumentException)
            {
                return Outcome(ConfigImportStatus.Failed, [], $"The backup of the {w.SourceId} file from {importRunId} is damaged ({e.Message}); nothing was restored, the file stays as it is.");
            }

            var file = files[w.SourceId];
            // Compared and put back byte for byte, so the file is exactly as it was (encoding, BOM, line endings).
            if (current.AsSpan().SequenceEqual(backup))
            {
                continue; // already as it was before the run
            }

            if (w.Sha256 is null || !string.Equals(Fingerprint(current), w.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                changedSince.Add(w.SourceId);
                continue;
            }

            plan.Add((file, current, backup, w.BackupName));
        }

        var left = changedSince.Count == 0 ? ""
            : $"The {string.Join(" and ", changedSince)} file changed after {importRunId} (or that run is too old to check), so it was left as it is; its earlier copy is in that run's backups.";
        if (plan.Count == 0)
        {
            return changedSince.Count > 0 ? Outcome(ConfigImportStatus.ChangedSince, [], left) : Outcome(ConfigImportStatus.Unchanged, []);
        }

        var restored = new List<WrittenConfigFile>();
        foreach (var (file, current, content, backupName) in plan)
        {
            try
            {
                var entry = new WrittenConfigFile(file.SourceId, backupName, Fingerprint(content));
                journal.Replacing(new RunJournalConfig(port.Id, port.AppName, entry, Fingerprint(current)));
                store.ReplaceAppConfig(file.Path, content, runId, backupName, expected: current);
                restored.Add(entry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // All or nothing (0.7), as for an import: a file already put back goes to the state it had a moment ago (its copy was made first, under this run), so an undo that
                // fails on the second file never leaves the app half undone.
                var stuck = new List<WrittenConfigFile>();
                foreach (var done in restored)
                {
                    var original = plan.First(p => p.File.SourceId == done.SourceId);
                    try
                    {
                        store.ReplaceAppConfig(original.File.Path, store.ReadBackupBytes(runId, done.BackupName) ?? throw new IOException("its copy is missing"), runId, done.BackupName + ".rollback",
                            expected: original.Content, keepEarlier: false);
                    }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                    {
                        stuck.Add(done);
                    }
                }

                var tail = stuck.Count == 0 ? "" : $" Putting back the {string.Join(", ", stuck.Select(s => s.SourceId))} file failed too: it stays restored.";
                return Outcome(ConfigImportStatus.Failed, stuck, $"Restoring the {file.SourceId} file failed: {e.Message}.{tail}");
            }
        }

        // The same look as after an import: an app that started meanwhile holds the imported settings and can save them again when it closes.
        if (AppRuns(port.Id, running))
        {
            return Outcome(ConfigImportStatus.SkippedAppRunning, restored,
                $"{port.AppName} started while its settings were being put back and can write the other ones back when it closes, so this isn't confirmed; close it and check its settings. {left}".TrimEnd());
        }

        var lost = restored.Where(r => !Holds(files[r.SourceId].Path, r.Sha256!)).Select(r => r.SourceId).ToList();
        if (lost.Count > 0)
        {
            return Outcome(ConfigImportStatus.Failed, restored, $"The {string.Join(" and ", lost)} file isn't what was put back: something changed it right after the undo. {left}".TrimEnd());
        }

        return changedSince.Count > 0
            ? Outcome(ConfigImportStatus.ChangedSince, restored, $"Partly restored from before {importRunId}. {left}")
            : Outcome(ConfigImportStatus.Applied, restored, $"Restored from before {importRunId}.");
    }

    /// <summary>
    /// Where a settings file that a run was about to replace stands now, for a run that never finished. A backup that is missing or cut short says the file was never touched: it is whole on the
    /// disk before the write. Otherwise the file itself says it, and one that is neither as before nor as written, or can't be read, is <see cref="ChangeState.Other"/>.
    /// </summary>
    public static ChangeState Check(RunJournalConfig config, byte[]? backup, Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (backup is null || !Same(Fingerprint(backup), config.BeforeSha256))
        {
            return ChangeState.NotMade;
        }

        if (ConfigCatalog.ById(config.PortId) is not { } port
            || (locate ?? ConfigLocator.Locate)(port).FirstOrDefault(f => f.SourceId == config.File.SourceId) is not { Exists: true } file)
        {
            return ChangeState.Other;
        }

        try
        {
            var now = Fingerprint(File.ReadAllBytes(file.Path));
            return Same(now, config.File.Sha256!) ? ChangeState.InPlace : Same(now, config.BeforeSha256) ? ChangeState.NotMade : ChangeState.Other;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ChangeState.Other;
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The SHA-256 of a file's bytes, in hex, as recorded for each file a run writes.</summary>
    public static string Fingerprint(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>
    /// Whether a process with this base name (no extension) is currently running, so writes can wait for it to close. When Windows can't say, the answer is yes: an app that can't be
    /// ruled out isn't written behind.
    /// </summary>
    public static bool IsRunning(string processBaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processBaseName);
        try
        {
            return Process.GetProcessesByName(processBaseName).Length > 0;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}
