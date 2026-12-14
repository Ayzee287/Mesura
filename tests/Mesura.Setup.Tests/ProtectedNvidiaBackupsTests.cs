using System.Text;
using Mesura.Core.Support;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Nvidia;

namespace Mesura.Setup.Tests;

/// <summary>
/// The protected NVIDIA profile backup (2026-12-12) on its own: what it keeps, what it believes and what it refuses. The access lists Windows gives an elevated Mesura can't be made here
/// without administrator rights, so the folder check is a stand-in that says "protected" for this test's root (the real one: <see cref="NvidiaElevatedRealWindowsTests"/>). The links
/// and the real file access-list check run for real.
/// </summary>
public sealed class ProtectedNvidiaBackupsTests : IDisposable
{
    private const string Run = "20261212T120000Z-setup";
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-vault-tests-").FullName;

    public void Dispose()
    {
        foreach (var link in Directory.EnumerateDirectories(_dir, "*", SearchOption.AllDirectories).Where(d => new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
        {
            Directory.Delete(link); // the link only, never what it points to
        }

        Directory.Delete(_dir, recursive: true);
    }

    private string Root => Directory.CreateDirectory(Path.Combine(_dir, "protected", "nvidia-backups")).FullName;

    private string? Trust(string folder) =>
        Path.GetFullPath(folder).StartsWith(Path.Combine(_dir, "protected"), StringComparison.OrdinalIgnoreCase) ? null : "any program you run can change it";

    private ProtectedNvidiaBackups Vault(bool elevated = true, Func<string, string?>? fileTrust = null) => new(() => elevated, () => Root, Trust, fileTrust ?? (_ => null));

    private static byte[] Backup(string value = "1") => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes($"""<?xml version="1.0" encoding="utf-16"?><ArrayOfProfile><Profile><ProfileName>Some Game</ProfileName><Executeables><string>game.exe</string></Executeables><Settings><ProfileSetting><SettingNameInfo /><SettingID>274197361</SettingID><SettingValue>{value}</SettingValue><ValueType>Dword</ValueType></ProfileSetting></Settings></Profile></ArrayOfProfile>""")];

    /// <summary>Makes <paramref name="link"/> a directory junction to <paramref name="target"/>, as any user can (no administrator rights needed).</summary>
    private static void Junction(string link, string target)
    {
        var run = new ToolProcess().Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "mklink", "/J", link, target], Environment.SystemDirectory, asShellUser: false,
            TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(run.Started && Directory.Exists(link), $"the junction couldn't be made: {run.Error}");
    }

    [Fact]
    public void What_is_kept_is_the_exports_own_bytes_and_it_opens_as_verified_with_the_same_check()
    {
        var content = Backup();

        var (kept, refusal) = Vault().Keep(Run, content);
        var opening = Vault().Open(Run);

        Assert.Null(refusal);
        Assert.Equal(ImportCheck.Of(content), kept);
        Assert.NotNull(opening.Backup);
        Assert.Equal(content, opening.Backup.Content);
        Assert.Equal(content, File.ReadAllBytes(opening.Backup.Path));
        Assert.Equal(kept, opening.Backup.Check);
        Assert.StartsWith(Root, opening.Backup.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Keeping_again_for_the_same_run_replaces_what_was_kept_and_never_mixes_the_two()
    {
        Vault().Keep(Run, Backup("1"));
        Vault().Keep(Run, Backup("2"));

        Assert.Equal(Backup("2"), Vault().Open(Run).Backup!.Content);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Root, Run)).Length);
    }

    [Fact]
    public void Without_administrator_rights_nothing_is_kept_and_nothing_is_opened()
    {
        var (kept, refusal) = Vault(elevated: false).Keep(Run, Backup());

        Assert.Null(kept);
        Assert.Contains("isn't running as administrator", refusal, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Root, Run)));

        Vault().Keep(Run, Backup());
        Assert.Equal(BackupRefusal.NotElevated, Vault(elevated: false).Open(Run).Refusal);
    }

    [Fact]
    public void A_place_that_does_not_pass_its_check_keeps_nothing_and_opens_nothing()
    {
        var unprotected = new ProtectedNvidiaBackups(() => true, () => Root, _ => "BUILTIN\\Users may write files here", _ => null);

        Assert.Null(unprotected.Keep(Run, Backup()).Kept);
        Assert.False(Directory.Exists(Path.Combine(Root, Run)));

        Vault().Keep(Run, Backup());
        var opening = unprotected.Open(Run);
        Assert.Null(opening.Backup);
        Assert.Equal(BackupRefusal.NotVerified, opening.Refusal);

        Assert.Null(new ProtectedNvidiaBackups(() => true, () => null, Trust, _ => null).Keep(Run, Backup()).Kept); // no protected root could be made: no fallback
    }

    [Fact]
    public void A_run_whose_folder_is_a_link_to_a_genuine_looking_backup_elsewhere_is_refused()
    {
        // A backup with a record that matches, made somewhere else and linked in where this run's folder belongs.
        Vault().Keep("20260101T000000Z-setup", Backup());
        var elsewhere = Path.Combine(_dir, "elsewhere");
        Directory.Move(Path.Combine(Root, "20260101T000000Z-setup"), elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, ProtectedNvidiaBackups.RecordName),
            File.ReadAllText(Path.Combine(elsewhere, ProtectedNvidiaBackups.RecordName)).Replace("20260101T000000Z-setup", Run, StringComparison.Ordinal));
        Junction(Path.Combine(Root, Run), elsewhere);

        var opening = Vault().Open(Run);

        Assert.Null(opening.Backup);
        Assert.Contains("is a link to somewhere else", opening.Reason, StringComparison.Ordinal);
        Assert.Null(Vault().Keep(Run, Backup()).Kept); // and nothing is written through it
        Assert.Equal(2, Directory.GetFiles(elsewhere).Length);
    }

    [Fact]
    public void A_root_reached_through_a_link_is_refused()
    {
        var real = Directory.CreateDirectory(Path.Combine(_dir, "protected", "real")).FullName;
        var link = Path.Combine(_dir, "protected", "linked");
        Junction(link, real);
        var vault = new ProtectedNvidiaBackups(() => true, () => link, Trust, _ => null);

        var (kept, refusal) = vault.Keep(Run, Backup());

        Assert.Null(kept);
        Assert.Contains("is a link to somewhere else", refusal, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(real));
    }

    [Fact]
    public void A_file_a_user_owns_does_not_pass_the_real_file_check_so_a_backup_written_without_administrator_rights_is_never_believed()
    {
        // Real access list, real owner: this process runs without administrator rights, so the file it writes is owned by the user.
        Vault().Keep(Run, Backup());
        var opening = Vault(fileTrust: ProgramFolderTrust.FileWhy).Open(Run);

        Assert.Null(opening.Backup);
        Assert.Equal(BackupRefusal.NotVerified, opening.Refusal);
        Assert.Contains("owned by", opening.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("..\\other")]
    [InlineData("C:\\Windows")]
    [InlineData("")]
    public void A_run_name_that_is_not_a_plain_name_is_refused(string runId)
    {
        Assert.Null(Vault().Keep(runId, Backup()).Kept);
        Assert.Equal(BackupRefusal.NotVerified, Vault().Open(runId).Refusal);
    }

    [Fact]
    public void An_empty_export_is_not_kept()
    {
        Assert.Null(Vault().Keep(Run, []).Kept);
    }

    [Fact]
    public void A_run_with_nothing_kept_is_missing_not_unverified()
    {
        Assert.Equal(BackupRefusal.Missing, Vault().Open(Run).Refusal);
    }

    [Fact]
    public void Discard_removes_the_runs_folder_and_nothing_else()
    {
        Vault().Keep(Run, Backup());
        Vault().Keep("20261212T130000Z-setup", Backup());

        Vault().Discard(Run);

        Assert.Equal(BackupRefusal.Missing, Vault().Open(Run).Refusal);
        Assert.NotNull(Vault().Open("20261212T130000Z-setup").Backup);
    }
}
