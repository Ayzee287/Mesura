using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mesura.Core.Support;

namespace Mesura.Setup.Windows.Nvidia;

/// <summary>A backup read from where only administrators can write and found to be the file its integrity record names: its path there, its bytes and the check for the import.</summary>
public sealed record VerifiedBackup(string Path, byte[] Content, ImportCheck Check);

/// <summary>Why a kept backup can't be used.</summary>
public enum BackupRefusal
{
    /// <summary>It can be used.</summary>
    None,

    /// <summary>This process isn't elevated: the backup is put back only by an elevated Mesura.</summary>
    NotElevated,

    /// <summary>No backup for this run is kept where only administrators can write (a backup an earlier Mesura made, or none).</summary>
    Missing,

    /// <summary>It is there but isn't what its record says, its record is missing or unreadable, or the place isn't protected: it is not used.</summary>
    NotVerified,
}

/// <summary>What opening a kept backup gave: the verified backup, or why there is none.</summary>
public sealed record BackupOpening(VerifiedBackup? Backup, BackupRefusal Refusal, string? Reason);

/// <summary>Where the NVIDIA profile backup that the restore imports with administrator rights is kept (2026-12-12).</summary>
public interface INvidiaBackupVault
{
    /// <summary>Keeps <paramref name="content"/> as <paramref name="runId"/>'s backup with its integrity record; the check, or why it wasn't kept (then nothing of it is kept).</summary>
    (ImportCheck? Kept, string? Refusal) Keep(string runId, byte[] content);

    /// <summary>The backup kept for <paramref name="runId"/>, verified against its record, or why it can't be used.</summary>
    BackupOpening Open(string runId);

    /// <summary>Removes what is kept for <paramref name="runId"/> (a backup step that failed after keeping it).</summary>
    void Discard(string runId);
}

/// <summary>
/// The NVIDIA profile backup kept where programs running as the user can't change it (2026-12-12, docs/nvidia-profile.md). The backup is put back with administrator rights after the
/// driver step, possibly after a restart, so the copy in the run's history folder (<c>%LOCALAPPDATA%</c>, which the user's programs can change) can't be what is imported. Here:
/// <list type="bullet">
///   <item>the backup and its integrity record (length, SHA-256, run id) are written by an elevated Mesura into <c>%ProgramData%\MesuraTools\nvidia-backups\&lt;run&gt;</c>, a folder made with an
///   access list that does not inherit and gives only the system and administrators the right to change anything (<see cref="ProtectedToolFolder"/>), checked after it is made;</item>
///   <item>before the restore, the folders up to the drive and both files must be no reparse point, the folders protected (<see cref="ProgramFolderTrust.Why"/>: owner, access list, parents),
///   the files owned by and changeable only by the system or administrators (<see cref="ProgramFolderTrust.FileWhy"/>), the record well formed and for this run, and the file of the recorded
///   length and SHA-256, read through a handle that blocks writers;</item>
///   <item>the import then copies the file again into a fresh protected folder and compares the copy with the same check (<see cref="ImportCheck"/>), so what NVIDIA Profile Inspector reads is
///   what was verified.</item>
/// </list>
/// Nothing falls back to the history copy: when this place can't be made, checked or read, the backup is not kept or not put back. The bytes are the export's own: no profile, program or setting
/// is left out (OD-1). Within the setup component this is the one other writer of files besides <see cref="SetupStore"/>, for this folder only.
/// </summary>
#pragma warning disable RS0030 // The NVIDIA tool owner's protected backup: files are written only into a protected folder under %ProgramData%\MesuraTools (class remarks).
[SupportedOSPlatform("windows")]
public sealed partial class ProtectedNvidiaBackups : INvidiaBackupVault
{
    /// <summary>The backup file's name in a run's folder.</summary>
    public const string BackupName = "profiles.nip";

    /// <summary>The integrity record's name in a run's folder.</summary>
    public const string RecordName = "integrity.json";

    private const int Schema = 1;
    private const long MaxBackupBytes = 16L << 20;
    private const long MaxRecordBytes = 4096;

    private readonly Func<bool> _elevated;
    private readonly Func<string?> _root;
    private readonly Func<string, string?> _folderTrust;
    private readonly Func<string, string?> _fileTrust;

    public ProtectedNvidiaBackups()
        : this(NvidiaTools.Elevated, () => ProtectedToolFolder.Persistent("nvidia-backups"), ProgramFolderTrust.Why, ProgramFolderTrust.FileWhy)
    {
    }

    /// <param name="elevated">Whether this process has administrator rights.</param>
    /// <param name="root">The protected folder the runs' folders are made in, or <c>null</c> when none could be made (<see cref="ProtectedToolFolder.Persistent"/>).</param>
    /// <param name="folderTrust">Why a folder can be changed by a non-administrator, or <c>null</c> (<see cref="ProgramFolderTrust.Why"/>).</param>
    /// <param name="fileTrust">Why a file can be changed by a non-administrator, or <c>null</c> (<see cref="ProgramFolderTrust.FileWhy"/>).</param>
    public ProtectedNvidiaBackups(Func<bool> elevated, Func<string?> root, Func<string, string?> folderTrust, Func<string, string?> fileTrust)
    {
        _elevated = elevated;
        _root = root;
        _folderTrust = folderTrust;
        _fileTrust = fileTrust;
    }

    public (ImportCheck? Kept, string? Refusal) Keep(string runId, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        const string NotKept = "The NVIDIA profile backup couldn't be kept where only administrators can change it";
        if (!_elevated())
        {
            return (null, $"{NotKept}: Mesura isn't running as administrator. Start Mesura as administrator and run the setup again.");
        }

        if (!RunIdPattern().IsMatch(runId ?? ""))
        {
            return (null, $"{NotKept}: '{runId}' isn't a run's name.");
        }

        if (content.LongLength == 0 || content.LongLength > MaxBackupBytes)
        {
            return (null, $"{NotKept}: the export is {content.LongLength} bytes.");
        }

        if (Place(out var why) is not { } root)
        {
            return (null, $"{NotKept}: {why}.");
        }

        var folder = Path.Combine(root, runId!);
        try
        {
            if (Directory.Exists(folder) || File.Exists(folder))
            {
                // A step that ran again for the same run (it was cancelled after keeping): what an elevated Mesura kept here before is replaced, never added to. A link is refused, not followed.
                if (new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return (null, $"{NotKept}: {folder} is a link to somewhere else.");
                }

                Directory.Delete(folder, recursive: true);
            }

            Directory.CreateDirectory(folder);
            if (Unprotected(folder) is { } folderWhy)
            {
                Discard(runId!);
                return (null, $"{NotKept}: {folder}: {folderWhy}.");
            }

            var check = ImportCheck.Of(content);
            WriteNew(Path.Combine(folder, BackupName), content);
            var record = JsonSerializer.Serialize(new Record(Schema, runId!, check.Length, check.Sha256));
            WriteNew(Path.Combine(folder, RecordName), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(record));

            // Read back the way the restore reads it: what is kept is only called kept when it verifies.
            var opening = Open(runId!);
            if (opening.Backup is null)
            {
                Discard(runId!);
                return (null, $"{NotKept}: it didn't read back as written ({opening.Reason}).");
            }

            return (check, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Discard(runId!);
            return (null, $"{NotKept}: {e.Message}");
        }
    }

    public BackupOpening Open(string runId)
    {
        const string NotUsed = "The NVIDIA profile backup kept where only administrators can change it can't be used";
        if (!_elevated())
        {
            return new(null, BackupRefusal.NotElevated, "Mesura isn't running as administrator, so the NVIDIA profile backup wasn't put back: it is checked and imported only by Mesura running as "
                + "administrator. Start Mesura as administrator and continue the setup.");
        }

        if (!RunIdPattern().IsMatch(runId ?? ""))
        {
            return new(null, BackupRefusal.NotVerified, $"{NotUsed}: '{runId}' isn't a run's name.");
        }

        if (Place(out var why) is not { } root)
        {
            return new(null, BackupRefusal.NotVerified, $"{NotUsed}: {why}.");
        }

        var folder = Path.Combine(root, runId!);
        var backup = Path.Combine(folder, BackupName);
        var recordPath = Path.Combine(folder, RecordName);
        try
        {
            if (!Directory.Exists(folder) && !File.Exists(folder))
            {
                return new(null, BackupRefusal.Missing, $"No NVIDIA profile backup for this setup is kept where only administrators can change it ({folder}).");
            }

            if (Unprotected(folder) is { } folderWhy)
            {
                return new(null, BackupRefusal.NotVerified, $"{NotUsed}: {folder}: {folderWhy}.");
            }

            foreach (var file in new[] { recordPath, backup })
            {
                if (!File.Exists(file))
                {
                    return new(null, BackupRefusal.NotVerified, $"{NotUsed}: {Path.GetFileName(file)} is missing.");
                }

                var fileWhy = new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint) ? "it is a link to somewhere else" : _fileTrust(file);
                if (fileWhy is not null)
                {
                    return new(null, BackupRefusal.NotVerified, $"{NotUsed}: {Path.GetFileName(file)}: {fileWhy}.");
                }
            }

            if (ReadRecord(recordPath, runId!, out var recordWhy) is not { } check)
            {
                return new(null, BackupRefusal.NotVerified, $"{NotUsed}: its integrity record {recordWhy}.");
            }

            byte[] content;
            using (var stream = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length != check.Length)
                {
                    return new(null, BackupRefusal.NotVerified, $"{NotUsed}: it is {stream.Length} bytes, and its record says {check.Length}.");
                }

                content = new byte[stream.Length];
                stream.ReadExactly(content);
            }

            if (!check.Matches(content.LongLength, Convert.ToHexString(SHA256.HashData(content))))
            {
                return new(null, BackupRefusal.NotVerified, $"{NotUsed}: its content isn't what its record says (SHA-256).");
            }

            return new(new VerifiedBackup(backup, content, check), BackupRefusal.None, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(null, BackupRefusal.NotVerified, $"{NotUsed}: {e.Message}");
        }
    }

    public void Discard(string runId)
    {
        if (!RunIdPattern().IsMatch(runId ?? "") || _root() is not { } root)
        {
            return;
        }

        var folder = Path.Combine(root, runId!);
        try
        {
            if (Directory.Exists(folder) && !new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next run of the same setup to replace; it is never used without its record verifying.
        }
    }

    /// <summary>The protected root, checked: no link anywhere up to the drive, and only administrators can change it.</summary>
    private string? Place(out string why)
    {
        if (_root() is not { } root)
        {
            why = "no folder only administrators can change could be made under ProgramData";
            return null;
        }

        if (Unprotected(root) is { } rootWhy)
        {
            why = $"{root}: {rootWhy}";
            return null;
        }

        why = "";
        return root;
    }

    /// <summary>Why <paramref name="folder"/> can't be trusted: a link in it or above it, or a non-administrator who can change it. <c>null</c> when it is protected.</summary>
    private string? Unprotected(string folder)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(folder)); dir is not null; dir = dir.Parent)
        {
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"{dir.FullName} is a link to somewhere else";
            }
        }

        return _folderTrust(folder);
    }

    private static void WriteNew(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    private static ImportCheck? ReadRecord(string path, string runId, out string why)
    {
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length is 0 or > MaxRecordBytes)
            {
                why = $"is {stream.Length} bytes";
                return null;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }

        Record? record;
        try
        {
            record = JsonSerializer.Deserialize<Record>(bytes);
        }
        catch (JsonException e)
        {
            why = $"can't be read ({e.Message})";
            return null;
        }

        why = record switch
        {
            null => "is empty",
            { Schema: not Schema } => $"has schema {record.Schema.ToString(CultureInfo.InvariantCulture)}, not {Schema.ToString(CultureInfo.InvariantCulture)}",
            _ when !string.Equals(record.RunId, runId, StringComparison.Ordinal) => $"is for another run ({record.RunId})",
            { Length: <= 0 or > MaxBackupBytes } => $"names a length of {record.Length.ToString(CultureInfo.InvariantCulture)} bytes",
            _ when record.Sha256 is null || !Sha256Pattern().IsMatch(record.Sha256) => "names no SHA-256",
            _ => "",
        };
        return why.Length == 0 ? new ImportCheck(record!.Length, record.Sha256!) : null;
    }

    private sealed record Record(int Schema, string RunId, long Length, string? Sha256);

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z-]{0,99}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex RunIdPattern();

    [GeneratedRegex("^[0-9A-F]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Pattern();
}
#pragma warning restore RS0030
