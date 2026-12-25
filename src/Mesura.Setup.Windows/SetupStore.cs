using System.Text;
using System.Text.RegularExpressions;
using Mesura.Core.Setup;
using Mesura.Core.Support;

namespace Mesura.Setup.Windows;

/// <summary>
/// The only class in the setup component that writes files. It writes these: an application's own config file
/// (replaced atomically, after the original is backed up), and, under its root, the backups, the run history (with the
/// files a run keeps, such as an NVIDIA profile backup), the unfinished setup's progress and Mesura's own app preferences.
/// The root defaults to <c>%LOCALAPPDATA%\Mesura\Setup</c>; tests pass a temporary folder.
/// <para>
/// Runs recorded before the rename to Mesura (D022) live under <c>%LOCALAPPDATA%\FpsUtility\Setup</c>. They are read
/// where they are — listed, shown, their backups found — and never moved, copied or deleted, so nothing is duplicated
/// and nothing is lost. Every new run is written under the Mesura root.
/// </para>
/// </summary>
public sealed partial class SetupStore
{
    private const string TempSuffix = ".mesura-tmp";

    /// <param name="root">Where new runs go; defaults to <c>%LOCALAPPDATA%\Mesura\Setup</c>.</param>
    /// <param name="legacyRoot">
    /// Where pre-rename runs are read from; defaults to <c>%LOCALAPPDATA%\FpsUtility\Setup</c> when
    /// <paramref name="root"/> is the default, and to none otherwise.
    /// </param>
    public SetupStore(string? root = null, string? legacyRoot = null)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Root = Path.GetFullPath(root ?? Path.Combine(DataFolder.Local(localAppData), "Setup"));
        var legacy = legacyRoot ?? (root is null ? Path.Combine(localAppData, LegacyIdentity.CodeName, "Setup") : null);
        LegacyRoot = legacy is null ? null : Path.GetFullPath(legacy);
    }

    public string Root { get; }

    /// <summary>The pre-rename root that is read but never written, or <c>null</c>.</summary>
    public string? LegacyRoot { get; }

    public string HistoryFolder => Path.Combine(Root, "history");

    private IEnumerable<string> HistoryFolders =>
        LegacyRoot is null ? [HistoryFolder] : [HistoryFolder, Path.Combine(LegacyRoot, "history")];

    /// <summary>
    /// Replaces an application's config file with <paramref name="text"/> (UTF-8, no BOM). The current file is first
    /// copied into the run's backup folder under <paramref name="backupName"/>, then the new text is written to a
    /// temporary file beside it and moved over the original, so the app never sees a half-written file.
    /// </summary>
    /// <returns>The full path of the backup copy.</returns>
    public string ReplaceAppConfig(string path, string text, string runId, string backupName)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ReplaceAppConfig(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text), runId, backupName, expected: null);
    }

    /// <summary>
    /// Replaces an application's config file with exactly these bytes (a backup put back as it was, BOM and line
    /// endings included), after copying the current file into the run's backup folder, as the text overload does.
    /// </summary>
    /// <param name="expected">
    /// What the caller read from the file (or wrote to it) and bases this replacement on; <c>null</c> to replace whatever is there. A file that holds something else by now was saved by
    /// its app or the user meanwhile and is left as it is.
    /// </param>
    /// <param name="keepEarlier">
    /// A run's copy of a file is what its undo puts back, so one that is there already and holds something else is never replaced: the file then stays as it is and this throws. Only a copy no undo
    /// uses (of what Mesura itself wrote a moment ago) may be replaced: <c>false</c>.
    /// </param>
    /// <returns>The full path of the backup copy.</returns>
    /// <exception cref="IOException">The file couldn't be replaced, or no longer holds <paramref name="expected"/>, or the run already keeps another copy under that name.</exception>
    public string ReplaceAppConfig(string path, byte[] content, string runId, string backupName, byte[]? expected, bool keepEarlier = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);

        var backupFolder = RunFolder(runId, "backups");
        var backup = Path.Combine(backupFolder, PlainName(backupName));

        var found = File.ReadAllBytes(path);
        if (expected is not null && !found.AsSpan().SequenceEqual(expected))
        {
            throw new IOException("the file was changed by something else meanwhile, so it was left as it is");
        }

        // On the disk before the app's file is touched, whole or not at all: a power cut right after the write must never leave a new file beside an empty or half a backup.
        if (!keepEarlier)
        {
            WriteDurably(backup, found);
        }
        else if (!File.Exists(backup))
        {
            WriteDurably(backup, found, replace: false);
        }
        else if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(found))
        {
            throw new IOException("this run already keeps an earlier copy of the file, which its undo needs, so the file was left as it is");
        }

        WriteDurably(path, content); // whole or not at all, also when the power goes: the original is replaced only by a file that is already on the disk
        return backup;
    }

    /// <summary>
    /// Removes the new file a write that died left beside an application's config file (<see cref="ReplaceAppConfig(string, string, string, string)"/> makes it and moves it into place). The app's
    /// file itself is never touched, and one that can't be removed stays: nothing depends on it.
    /// </summary>
    public static void RemoveUnfinishedAppConfig(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
#pragma warning disable RS0030 // The setup component's one file writer: its own temporary file (class remarks).
            File.Delete(path + TempSuffix);
#pragma warning restore RS0030
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The id for a run that starts now: <see cref="SetupRun.NewId"/>, or the next free second when a run of the same kind in this one already has its folder. Sharing it would write over that
    /// run's record and backups, and it could never be undone. The record's own start time stays the real one.
    /// <para>Two processes that ask in the same instant, before either has a folder, don't get the same id either: an id is claimed with a named kernel object, which this process keeps until it
    /// ends. By then the run has its folder, or it left nothing that could be written over. Nothing is written to the disk for a claim.</para>
    /// </summary>
    public string NewRunId(DateTimeOffset startedUtc, string operation)
    {
#pragma warning disable RS0030 // The one production caller: everything else asks the store, which knows the runs that are there.
        for (var at = startedUtc; ; at = at.AddSeconds(1))
        {
            var id = SetupRun.NewId(at, operation);
            // Claimed first, then looked for: a process that let its claim go has its folder by then.
            if (Claim(id) && !HistoryFolders.Any(h => Directory.Exists(Path.Combine(h, PlainName(id)))))
            {
                return id;
            }
        }
#pragma warning restore RS0030
    }

    private static readonly System.Collections.Concurrent.ConcurrentBag<EventWaitHandle> ClaimedIds = [];

    /// <summary>Whether this call is the first on this PC to ask for this run id in this history folder.</summary>
    private bool Claim(string id)
    {
        var folder = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(HistoryFolder.ToUpperInvariant())))[..32];
        try
        {
            var claim = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Global\Mesura.Run.{folder}.{id}", out var first);
            if (first)
            {
                ClaimedIds.Add(claim);
            }
            else
            {
                claim.Dispose();
            }

            return first;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // it is there, held by a Mesura with other rights (one running as administrator)
        }
        catch (Exception e) when (e is IOException or WaitHandleCannotBeOpenedException)
        {
            return true; // Windows can't keep a claim now: the folder alone decides, as for two runs of one process after the other
        }
    }

    /// <summary>
    /// Writes (or replaces) a run's history record, <c>history\&lt;runId&gt;\run.json</c>, durably: a temporary file, flushed, then moved over the old
    /// one, so a power cut leaves the old record or the new one, never half of one (a setup rewrites its record after every step). The record now holds
    /// what the run's journal held, so the journal is removed after it.
    /// </summary>
    /// <param name="keepJournal">For a record that is only rewritten and holds nothing of a journal that may be there (one of a sitting that died and wasn't recovered yet): the journal stays.</param>
    /// <returns>The full path written.</returns>
    public string WriteRunRecord(string runId, string json, bool keepJournal = false)
    {
        ArgumentNullException.ThrowIfNull(json);
        var path = Path.Combine(RunFolder(runId), "run.json");
        WriteDurably(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json));
        if (!keepJournal)
        {
            DeleteJournal(runId);
        }

        return path;
    }

    /// <summary>The recorded runs that can be read, newest first; Activity names an unreadable record itself.</summary>
    /// <param name="newest">Only so many of the newest records; all of them by default.</param>
    public IReadOnlyList<SetupRun> ReadRuns(int? newest = null)
    {
        var runs = new List<SetupRun>();
        foreach (var id in ListRuns().Take(newest ?? int.MaxValue))
        {
            try
            {
                if (ReadRunRecord(id) is { } json)
                {
                    runs.Add(SetupRun.FromJson(json));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or ArgumentException)
            {
                // skipped: it says nothing either way
            }
        }

        return runs;
    }

    /// <summary>
    /// The ids of recorded runs, newest first (ids start with a UTC time stamp), from the Mesura history and the
    /// pre-rename one. An id present in both is listed once.
    /// </summary>
    public IReadOnlyList<string> ListRuns() =>
        [.. HistoryFolders
            .Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .Where(d => File.Exists(Path.Combine(d, "run.json")))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderDescending(StringComparer.Ordinal)];

    /// <summary>The folder holding a run's record and backups (Mesura history first), or <c>null</c> if there is none.</summary>
    public string? FindRunFolder(string runId)
    {
        var name = PlainName(runId);
        return HistoryFolders.Select(h => Path.Combine(h, name)).FirstOrDefault(d => File.Exists(Path.Combine(d, "run.json")));
    }

    /// <summary>The text of a config file a run backed up, or <c>null</c> when the run or the backup isn't there.</summary>
    public string? ReadBackup(string runId, string backupName) => BackupPath(runId, backupName) is { } path ? File.ReadAllText(path) : null;

    /// <summary>The exact bytes of a config file a run backed up, or <c>null</c> when the run or the backup isn't there.</summary>
    public byte[]? ReadBackupBytes(string runId, string backupName) => BackupPath(runId, backupName) is { } path ? File.ReadAllBytes(path) : null;

    /// <summary>A run's backup. A record rebuilt from an interrupted run (<see cref="RunJournal.RecoveredId"/>) names the backups that run made, which stay in its own folder.</summary>
    private string? BackupPath(string runId, string backupName)
    {
        string? In(string run) => HistoryFolders.Select(h => Path.Combine(h, PlainName(run), "backups", PlainName(backupName))).FirstOrDefault(File.Exists);
        return In(runId) ?? (RunJournal.RecoveredFrom(runId) is { } from ? In(from) : null);
    }

    /// <summary>Mesura's own app preferences (language, start-up) as they are on the disk, or <c>null</c> when there is no such file, and only then.</summary>
    /// <exception cref="IOException">It is there and can't be read now.</exception>
    /// <exception cref="UnauthorizedAccessException">The same: Windows refuses access.</exception>
    public byte[]? ReadAppSettings() => ReadIfThere(Path.Combine(Root, AppSettingsFile));

    /// <summary>The copy of the preferences as they last read or saved whole (<c>app-settings.last-good.json</c>), or <c>null</c> when there is none.</summary>
    public byte[]? ReadAppSettingsCopy() => ReadIfThere(Path.Combine(Root, AppSettingsCopyFile));

    /// <summary>"No file" is what opening it says. <see cref="File.Exists(string)"/> also answers no for a file whose folder can't be read, and that one is there.</summary>
    private static byte[]? ReadIfThere(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps a preferences file that couldn't be read whole, byte for byte, under a name of its own (<c>app-settings.unreadable-&lt;time&gt;.json</c>), and reads the copy back. Never written over an
    /// earlier one.
    /// </summary>
    /// <returns>The full path of the copy.</returns>
    /// <exception cref="IOException">It couldn't be kept: the caller doesn't replace the file.</exception>
    public string KeepUnreadableAppSettings(byte[] content, DateTimeOffset now) => KeepBeside(Path.Combine(Root, AppSettingsFile), content, now);

    /// <summary>The same for the copy (<c>app-settings.last-good.unreadable-&lt;time&gt;.json</c>).</summary>
    public string KeepUnreadableAppSettingsCopy(byte[] content, DateTimeOffset now) => KeepBeside(Path.Combine(Root, AppSettingsCopyFile), content, now);

    private static string KeepBeside(string path, byte[] content, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(content);
        var kept = Directory.GetFiles(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.unreadable-*{Path.GetExtension(path)}");
        if (kept.FirstOrDefault(k => File.ReadAllBytes(k).AsSpan().SequenceEqual(content)) is { } same)
        {
            return same; // kept by an earlier try that got no further
        }

        var name = $"{Path.GetFileNameWithoutExtension(path)}.unreadable-{now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", System.Globalization.CultureInfo.InvariantCulture)}{Path.GetExtension(path)}";
        var copy = Path.Combine(Path.GetDirectoryName(path)!, name);
        WriteDurably(copy, content, replace: false);
        return File.ReadAllBytes(copy).AsSpan().SequenceEqual(content) ? copy : throw new IOException($"The copy {name} doesn't read back as it was written.");
    }

    /// <summary>Writes the copy <see cref="ReadAppSettingsCopy"/> reads.</summary>
    public void WriteAppSettingsCopy(string json) => WriteWhole(AppSettingsCopyFile, json);

    /// <summary>Writes Mesura's own app preferences, <c>app-settings.json</c> under the root, replacing them whole or, when anything fails, not at all.</summary>
    public void WriteAppSettings(string json) => WriteWhole(AppSettingsFile, json);

    private void WriteWhole(string name, string json)
    {
        ArgumentNullException.ThrowIfNull(json);
#pragma warning disable RS0030 // The setup component's one file writer: Mesura's own preferences (class remarks).
        Directory.CreateDirectory(Root);
#pragma warning restore RS0030
        WriteDurably(Path.Combine(Root, name), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json));
    }

    /// <summary>The firmware readings of the last two different visits to the BIOS &amp; Firmware page (<c>firmware-history.json</c> under the root), or <c>null</c> before the first.</summary>
    public string? ReadFirmwareHistory()
    {
        var path = Path.Combine(Root, FirmwareHistoryFile);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>Writes those readings, replacing the file whole. They are values only: no serial numbers, no names.</summary>
    public void WriteFirmwareHistory(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var path = Path.Combine(Root, FirmwareHistoryFile);
        var temp = path + TempSuffix;
#pragma warning disable RS0030 // The setup component's one file writer: Mesura's own firmware readings (class remarks).
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(temp, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json));
        File.Move(temp, path, overwrite: true);
#pragma warning restore RS0030
    }

    private const string FirmwareHistoryFile = "firmware-history.json";

    private const string AppSettingsFile = "app-settings.json";

    private const string AppSettingsCopyFile = "app-settings.last-good.json";

    private const string PendingSetupFile = "pending-setup.json";

    /// <summary>The unfinished setup (<c>pending-setup.json</c> under the root), or <c>null</c> when there is none.</summary>
    public string? ReadPendingSetup()
    {
        var path = Path.Combine(Root, PendingSetupFile);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>Writes the unfinished setup's progress, replacing it whole (written after every step).</summary>
    public void WritePendingSetup(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var path = Path.Combine(Root, PendingSetupFile);
#pragma warning disable RS0030 // The setup component's one file writer: its own unfinished-setup record (class remarks).
        Directory.CreateDirectory(Root);
#pragma warning restore RS0030
        WriteDurably(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json));
    }

    /// <summary>Keeps an unfinished setup this build can't read under a name of its own before a new one takes its place, as <see cref="KeepUnreadableAppSettings"/> does.</summary>
    /// <exception cref="IOException">It can't be kept: the caller doesn't replace it.</exception>
    public string? KeepUnreadablePendingSetup(DateTimeOffset now)
    {
        var path = Path.Combine(Root, PendingSetupFile);
        return ReadIfThere(path) is { } content ? KeepBeside(path, content, now) : null;
    }

    /// <summary>Removes the unfinished-setup record once every step is finished, or when the user discards the rest.</summary>
    public void ClearPendingSetup()
    {
        var path = Path.Combine(Root, PendingSetupFile);
#pragma warning disable RS0030 // The setup component's one file writer: its own unfinished-setup record (class remarks).
        File.Delete(path);
#pragma warning restore RS0030
    }

    /// <summary>
    /// Keeps a file a run produced in the run's folder, <c>history\&lt;runId&gt;\files\&lt;name&gt;</c> (the NVIDIA profile
    /// backup), so it is there to put back and to read later.
    /// </summary>
    /// <returns>The full path written.</returns>
    public string KeepRunFile(string runId, string name, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = Path.Combine(RunFolder(runId, "files"), PlainName(name));
        WriteDurably(path, content);
        return path;
    }

    /// <summary>The path of a file a run kept, or <c>null</c> when the run or the file isn't there.</summary>
    public string? RunFilePath(string runId, string name) =>
        HistoryFolders.Select(h => Path.Combine(h, PlainName(runId), "files", PlainName(name))).FirstOrDefault(File.Exists);

    /// <summary>The text of a run's record, or <c>null</c> if there is no such run.</summary>
    public string? ReadRunRecord(string runId) =>
        FindRunFolder(runId) is { } folder ? File.ReadAllText(Path.Combine(folder, "run.json")) : null;

    private string RunFolder(string runId, string? sub = null)
    {
        var folder = Path.Combine(HistoryFolder, PlainName(runId));
        if (sub is not null)
        {
            folder = Path.Combine(folder, sub);
        }

#pragma warning disable RS0030 // Folders for the setup component's own history (class remarks).
        Directory.CreateDirectory(folder);
#pragma warning restore RS0030
        return folder;
    }

    /// <summary>One plain file or folder name, so nothing can be written outside the root.</summary>
    private static string PlainName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !PlainNamePattern().IsMatch(name) || name.Trim('.').Length == 0)
        {
            throw new ArgumentException($"'{name}' is not a plain file name.", nameof(name));
        }

        return name;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainNamePattern();
}
