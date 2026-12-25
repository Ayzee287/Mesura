using Mesura.Core.Apps;
using Mesura.Core.Config;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Config;
using Mesura.Setup.Windows.Profiles;

namespace Mesura.Setup.Tests;

/// <summary>
/// What an import of app settings, or its undo, leaves behind when Mesura dies in the middle: the app's files are temporary ones, "the crash" is the history folder as it is on disk at that
/// moment, copied away and recovered as the next start would find it. What counts is that the files can be put back byte for byte afterwards, and that nothing is claimed that wasn't checked.
/// </summary>
public sealed class ConfigCrashTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private const string InstallText = "\"InstallConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"AutoUpdateWindowEnabled\"\t\t\"0\"\n\t\t\t}\n\t\t}\n\t}\n}\n";
    private const string AccountText = "\"UserLocalConfigStore\"\n{\n\t\"system\"\n\t{\n\t\t\"EnableGameOverlay\"\t\t\"1\"\n\t}\n}\n";
    private static readonly ConfigPortDefinition Steam = ConfigCatalog.ById("steam")!;

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-config-crash-").FullName;
    private readonly string _install;
    private readonly string _account;
    private int _crashes;

    public ConfigCrashTests()
    {
        _install = Path.Combine(_dir, "config.vdf");
        _account = Path.Combine(_dir, "localconfig.vdf");
        File.WriteAllText(_install, InstallText);
        File.WriteAllText(_account, AccountText);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SetupStore Store() => new(Path.Combine(_dir, "live"));

    private (string Install, string Account) Files => (File.ReadAllText(_install), File.ReadAllText(_account));

    private IReadOnlyList<LocatedConfigFile> Locate(ConfigPortDefinition port) =>
        [new LocatedConfigFile("install", Format.Vdf, _install, File.Exists(_install)), new LocatedConfigFile("account", Format.Vdf, _account, File.Exists(_account))];

    private static ConfigBundleFile Bundle() => ConfigBundleFile.Load(ConfigBundleFile.Save(
        [new AppConfigBundle("steam", "Steam", new Dictionary<string, string> { ["steam.autoUpdateWindow"] = "1", ["steam.overlay.enabled"] = "0" }, [])], "2026-12-24T00:00:00Z"));

    /// <summary>The history as a crash leaves it now, in a store of its own.</summary>
    private SetupStore Crash(SetupStore live)
    {
        var copy = new SetupStore(Path.Combine(_dir, $"crash{++_crashes}"));
        foreach (var file in Directory.EnumerateFiles(live.HistoryFolder, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy.HistoryFolder, Path.GetRelativePath(live.HistoryFolder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return copy;
    }

    private RecoveredRun Recover(SetupStore store)
    {
        var report = RunRecovery.Recover(store, _ => ChangeState.InPlace, (_, _) => false, () => Now.AddMinutes(5), Locate);
        Assert.Empty(report.Problems);
        Assert.Empty(store.ReadJournals());
        Assert.Empty(RunRecovery.Recover(store, _ => ChangeState.InPlace, (_, _) => false, () => Now.AddMinutes(6), Locate).Recovered); // once
        return Assert.Single(report.Recovered);
    }

    private ConfigImportOutcome Undo(SetupStore store, SetupRun run) =>
        ConfigService.RestoreBackups(Steam, run.Id, Assert.Single(run.Config).Written, store, "20261224T100000Z-config-restore", Locate, _ => false);

    /// <summary>A second look for the running app comes after the last file is written and before anything is recorded: the moment to die.</summary>
    private static Func<string, bool> AfterWriting(Action die)
    {
        var asked = 0;
        return _ =>
        {
            if (asked++ == 1)
            {
                die();
            }

            return false;
        };
    }

    [Fact]
    public void An_import_that_dies_before_its_record_is_found_called_unchecked_and_undone_byte_for_byte()
    {
        var store = Store();
        SetupStore? dead = null;
        ConfigService.Import(Bundle(), [Steam], store, "20261224T090000Z-config-import", Locate, AfterWriting(() => dead = Crash(store)));
        Assert.NotEqual((InstallText, AccountText), Files);

        var found = Recover(dead!);

        Assert.Equal(2, found.Findings.Config);
        var record = SetupRun.FromJson(dead!.ReadRunRecord("20261224T090000Z-config-import-interrupted")!);
        Assert.True(record.WasInterrupted);
        Assert.Equal("config-import", record.Operation);
        var steam = Assert.Single(record.Config);
        Assert.Equal((ConfigImportStatus.Failed, 0, 2), (steam.Status, steam.Applied.Count, steam.Written.Count)); // nothing is called applied
        Assert.False(record.Ok);

        Assert.Equal(ConfigImportStatus.Applied, Undo(dead, record).Status);
        Assert.Equal((InstallText, AccountText), Files);
    }

    [Fact]
    public void An_app_with_one_of_its_two_files_written_is_found_with_that_file_only()
    {
        var store = Store();
        var id = "20261224T090000Z-config-import";
        ConfigService.Import(Bundle(), [Steam], store, id, Locate, _ => false);
        File.WriteAllText(_account, AccountText); // the second file as before: the process died between its journal line and the write

        var record = Recover(store).Record!;

        Assert.Equal(["install"], Assert.Single(record.Config).Written.Select(w => w.SourceId));
        Assert.Equal(ConfigImportStatus.Applied, Undo(store, record).Status);
        Assert.Equal((InstallText, AccountText), Files);
    }

    /// <summary>
    /// The process died after the new file was written beside the app's own and before it took its place (seen in Windows Sandbox on 2026-12-25). The app's file is whole and as before; the other one
    /// must not stay in the app's folder. One beside a file this run never named isn't this run's to remove.
    /// </summary>
    [Fact]
    public void The_file_written_beside_the_apps_own_goes_when_the_run_is_recovered()
    {
        var store = Store();
        var id = "20261224T090000Z-config-import";
        ConfigService.Import(Bundle(), [Steam], store, id, Locate, _ => false);
        File.WriteAllText(_account, AccountText);
        File.WriteAllText(_account + ".mesura-tmp", "\"half of the new one");
        var other = Path.Combine(_dir, "other.vdf.mesura-tmp");
        File.WriteAllText(other, "not of this run");

        var record = Recover(store).Record!;

        Assert.False(File.Exists(_account + ".mesura-tmp"));
        Assert.True(File.Exists(other));
        Assert.Equal(AccountText, File.ReadAllText(_account));
        Assert.Equal(ConfigImportStatus.Applied, Undo(store, record).Status);
        Assert.Equal((InstallText, AccountText), Files);
    }

    /// <summary>Another program holds it: the run is recovered all the same, because what can be undone doesn't depend on it.</summary>
    [Fact]
    public void A_file_beside_the_apps_own_that_cant_be_removed_doesnt_stop_the_recovery()
    {
        var store = Store();
        ConfigService.Import(Bundle(), [Steam], store, "20261224T090000Z-config-import", Locate, _ => false);
        using (new FileStream(_account + ".mesura-tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Equal(2, Assert.Single(Recover(store).Record!.Config).Written.Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_whose_backup_isnt_whole_was_never_touched(bool cutShort)
    {
        var store = Store();
        var id = "20261224T090000Z-config-import";
        new RunJournalFile(store, id, "config-import", Now).Replacing(new RunJournalConfig("steam", "Steam",
            new WrittenConfigFile("install", "steam-install.vdf", new string('A', 64)), ConfigService.Fingerprint(File.ReadAllBytes(_install))));
        if (cutShort)
        {
            var backups = Directory.CreateDirectory(Path.Combine(store.HistoryFolder, id, "backups")).FullName;
            File.WriteAllText(Path.Combine(backups, "steam-install.vdf"), InstallText[..20]);
        }

        File.WriteAllText(_install, "\"saved by the app since\"\n{\n}\n");

        Assert.Null(Recover(store).Record);
        Assert.Empty(store.ListRuns());
    }

    [Fact]
    public void A_file_the_app_saved_after_the_crash_is_named_and_undo_leaves_it_alone()
    {
        var store = Store();
        ConfigService.Import(Bundle(), [Steam], store, "20261224T090000Z-config-import", Locate, _ => false);
        var saved = File.ReadAllText(_account).Replace("\"0\"", "\"1\"\n\t\t\"Newer\"\t\t\"7\"", StringComparison.Ordinal);
        File.WriteAllText(_account, saved);

        var record = Recover(store).Record!;
        var undo = Undo(store, record);

        Assert.Equal(ConfigImportStatus.ChangedSince, undo.Status);
        Assert.Equal((InstallText, saved), Files);
    }

    [Fact]
    public void An_undo_that_dies_is_found_and_the_original_run_can_be_undone_again()
    {
        var store = Store();
        var id = "20261224T090000Z-config-import";
        var import = ConfigService.Import(Bundle(), [Steam], store, id, Locate, _ => false).Single();
        store.WriteRunRecord(id, SetupRun.Create(id, "config-import", null, "s", "f", [], [import]).ToJson());
        var written = File.ReadAllText(_account);
        SetupStore? dead = null;
        ConfigService.RestoreBackups(Steam, id, import.Written, store, "20261224T093000Z-config-restore", Locate, AfterWriting(() => dead = Crash(store)));
        File.WriteAllText(_account, written); // it died before the second file

        var record = Recover(dead!).Record!;

        Assert.Equal("config-restore", record.Operation);
        Assert.Equal(["install"], Assert.Single(record.Config).Written.Select(w => w.SourceId));
        var original = SetupRun.FromJson(dead!.ReadRunRecord(id)!);
        Assert.DoesNotContain(id, UndoHistory.PutBack([original, record]).Keys); // its Undo is still offered
        Assert.Equal(ConfigImportStatus.Applied, Undo(dead, original).Status);
        Assert.Equal((InstallText, AccountText), Files);
    }

    [Fact]
    public void A_file_that_cant_be_kept_in_the_journal_first_is_not_written()
    {
        var store = Store();
        var id = "20261224T090000Z-config-import";
        Directory.CreateDirectory(Path.Combine(store.HistoryFolder, id, RunJournal.FileName)); // a folder where the journal should be: nothing can be appended

        var outcome = ConfigService.Import(Bundle(), [Steam], store, id, Locate, _ => false).Single();

        Assert.Equal((ConfigImportStatus.Failed, 0), (outcome.Status, outcome.Written.Count));
        Assert.Equal((InstallText, AccountText), Files);
    }

    /// <summary>A run has one journal: a saved setup that also changes Windows settings keeps the settings files in the same one, and its record says each once.</summary>
    [Fact]
    public void A_saved_setup_keeps_the_settings_files_in_its_own_journal()
    {
        var store = Store();
        SetupStore? dead = null;
        var installer = new AppInstallService(new NoWinget());
        var plan = ProfileRunner.Plan(new SetupProfile("Test", "", ["steam"], [], null, [], [], []), _dir, AppCatalog.Default, installer, TestPlanning.For(new TestPlanning.EmptyWindows()))
            with { Bundle = Bundle(), Ports = [Steam] };

        var run = ProfileRunner.Run(plan, installer, store, () => Now, null, CancellationToken.None, locate: Locate, isRunning: AfterWriting(() => dead = Crash(store)));

        var journal = RunJournal.Parse(Assert.Single(dead!.ReadJournals()).Text)!;
        Assert.False(journal.Torn); // a second journal of its own would have left a second header line here
        Assert.Equal(("profile", 2), (journal.Header.Operation, journal.Config.Count));
        Assert.Equal(2, Recover(dead).Findings.Config);
        Assert.Empty(store.ReadJournals());
        Assert.Equal(2, Assert.Single(run.Config).Written.Count);
    }

    [Fact]
    public void A_crash_after_the_record_and_before_the_journal_goes_says_nothing_twice()
    {
        var store = Store();
        var id = "20261224T090000Z-config-import";
        var journal = new RunJournalFile(store, id, "config-import", Now);
        var import = ConfigService.Import(Bundle(), [Steam], store, id, Locate, _ => false, journal).Single();
        var text = Assert.Single(store.ReadJournals()).Text;
        store.WriteRunRecord(id, SetupRun.Create(id, "config-import", null, "s", "f", [], [import]).ToJson());
        File.WriteAllText(Path.Combine(store.HistoryFolder, id, RunJournal.FileName), text);

        Assert.Null(Recover(store).Record);
        Assert.Equal([id], store.ListRuns());
    }

    private sealed class NoWinget : IWingetRunner
    {
        public bool IsAvailable() => true;

        public WingetRunResult List(AppPackage package) => new(true, WingetOutput.NoApplicationsFound, "");

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => new(true, 1);
    }
}
