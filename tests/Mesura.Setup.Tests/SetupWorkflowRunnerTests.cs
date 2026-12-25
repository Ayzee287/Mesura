using System.Text;
using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Core.Nvidia;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Nvidia;
using Mesura.Setup.Windows.Workflow;

namespace Mesura.Setup.Tests;

/// <summary>
/// A whole setup (D031) against stand-ins only — a winget that remembers, an in-memory registry, NVIDIA tools that keep
/// their profiles in memory and temporary folders: the steps run in order and record into one history entry, the driver
/// step waits for the user and the setup continues after it without repeating anything, a profile backup is put back and
/// verified, an install from Apps leaves an unfinished setup alone, and a cancelled step runs again.
/// </summary>
public sealed class SetupWorkflowRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-setup-tests-").FullName;
    private DateTimeOffset _now = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Where the stand-in for the protected backup place is (2026-12-12). The real access lists need an elevated process (<see cref="NvidiaElevatedRealWindowsTests"/>); here the folder
    /// trust says "protected" for this folder and "user-writable" for anything else, so what these tests show is everything the vault checks on top of the access list.
    /// </summary>
    private string VaultRoot => Directory.CreateDirectory(Path.Combine(_dir, "protected", "nvidia-backups")).FullName;

    private string? VaultTrust(string folder) =>
        Path.GetFullPath(folder).StartsWith(Path.Combine(_dir, "protected"), StringComparison.OrdinalIgnoreCase) ? null : "any program you run can change it";

    private ProtectedNvidiaBackups Vault(bool elevated = true) => new(() => elevated, () => VaultRoot, VaultTrust, _ => null);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeWinget : IWingetRunner
    {
        public HashSet<string> Installed { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Ran { get; } = [];

        public Action<string>? OnInstall { get; set; }

        /// <summary>A package's exit code (0 when not set); a package in <see cref="NeverRegisters"/> exits 0 but never shows as installed afterwards.</summary>
        public Dictionary<string, int> Exit { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> NeverRegisters { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether an installer started here would get an administrator token (MQ-03); unknown by default, as on a PC Mesura can't read.</summary>
        public bool? SeesAdministrator { get; set; }

        public bool? InstallerSeesAdministrator(AppPackage package) => SeesAdministrator;

        public bool IsAvailable() => true;

        public WingetRunResult List(AppPackage package) => Installed.Contains(package.WingetId)
            ? new WingetRunResult(true, 0, $"Name Id\n----------\n{package.Name} {package.WingetId}")
            : new WingetRunResult(true, WingetOutput.NoApplicationsFound);

        /// <summary>What an update does to the installed package (a test sets the newer version in place).</summary>
        public Action? OnUpgrade { get; set; }

        public WingetRunResult Upgrade(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            Ran.Add("upgrade " + package.WingetId);
            OnUpgrade?.Invoke();
            return new WingetRunResult(true, 0);
        }

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            Ran.Add(package.WingetId);
            var code = Exit.GetValueOrDefault(package.WingetId);
            if (code == 0 && !NeverRegisters.Contains(package.WingetId))
            {
                Installed.Add(package.WingetId);
            }

            OnInstall?.Invoke(package.WingetId);
            return new WingetRunResult(true, code);
        }
    }

    /// <summary>NVIDIA tools whose driver profiles live in memory, as NVIDIA Profile Inspector would export them.</summary>
    private sealed class FakeNvidia(FakeWinget winget) : INvidiaTools
    {
        public string Profiles { get; set; } = NipWith("10240");

        public List<string> Imported { get; } = [];

        public int Launches { get; private set; }

        /// <summary>What the automated route answers; by default it is not attempted, which leaves the guided route.</summary>
        public NvAutomationOutcome Automation { get; set; } = new(false, false, "");

        public NvidiaTarget? AutomatedFor { get; private set; }

        public NvPreflight? Preflight { get; private set; }

        public NvAutomationOutcome AutomateDriver(NvidiaTarget target, string nvCleanstallPath, NvPreflight preflight, Func<NvInstallChecklist, bool> confirmInstall, Action<string> progress,
            CancellationToken cancellationToken)
        {
            AutomatedFor = target;
            Preflight = preflight;
            progress("Setting NVCleanstall up");
            return Automation;
        }

        /// <summary>When set, an import "succeeds" (exit 0) without changing anything, as a failed silent import does.</summary>
        public bool ImportIgnored { get; set; }

        public Version InspectorVersion { get; set; } = new(3, 0, 2, 3);

        public string? ExportError { get; set; }

        public string? FindNvCleanstall() => winget.Installed.Contains("TechPowerUp.NVCleanstall") ? @"C:\Program Files\NVCleanstall\NVCleanstall.exe" : null;

        public string? LaunchNvCleanstall(string path)
        {
            Launches++;
            return null;
        }

        public ProfileInspector? FindProfileInspector() =>
            winget.Installed.Contains("Orbmu2k.nvidiaProfileInspector") ? new ProfileInspector(@"C:\npi\nvidiaProfileInspector.exe", InspectorVersion) : null;

        /// <summary>When set, the export hands back exactly these bytes (a half-written file, say) instead of the stand-in's profiles.</summary>
        public byte[]? ExportBytes { get; set; }

        /// <summary>When set, the user-token export hands back these bytes: a file a program running as the user wrote beside a per-user tool. The trusted export never sees them.</summary>
        public string? UserTokenForgery { get; set; }

        public ProfileExport Export(ProfileInspector inspector, CancellationToken cancellationToken) =>
            UserTokenForgery is { } forged ? new([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(forged)], null) : Driver();

        private ProfileExport Driver() =>
            ExportError is { } error ? new(null, error) : new(ExportBytes ?? [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Profiles)], null);

        public ProfileExport ExportTrusted(ProfileInspector inspector, CancellationToken cancellationToken)
        {
            BackupExports++;
            return Driver();
        }

        /// <summary>How many exports were asked for a backup (the administrator-only route).</summary>
        public int BackupExports { get; private set; }

        /// <summary>Imports refused because the file wasn't the one the check names: the real tool compares while it copies, and starts nothing then.</summary>
        public List<string> Refused { get; } = [];

        /// <summary>The checks the imports were asked with, in order.</summary>
        public List<ImportCheck> Checks { get; } = [];

        public string? MergeImport(ProfileInspector inspector, string nipPath, ImportCheck check, CancellationToken cancellationToken)
        {
            Checks.Add(check);
            if (!check.Matches(ImportCheck.Of(File.ReadAllBytes(nipPath)).Length, ImportCheck.Of(File.ReadAllBytes(nipPath)).Sha256))
            {
                Refused.Add(nipPath);
                return "The profile file isn't the file Mesura checked, so it wasn't imported and nothing was changed.";
            }

            Imported.Add(nipPath);
            if (!ImportIgnored)
            {
                Profiles = Merge(Profiles, NipFile.Decode(File.ReadAllBytes(nipPath)));
            }

            return null;
        }

        /// <summary>A merge import as NVIDIA Profile Inspector does it: each profile by name, each setting by id stored over.</summary>
        private static string Merge(string current, string imported)
        {
            var profiles = NipFile.Parse(current).Select(p => (p.Name, p.Executables, Settings: p.Settings.ToDictionary(s => s.Id))).ToList();
            foreach (var profile in NipFile.Parse(imported))
            {
                var target = profiles.FirstOrDefault(t => t.Name == profile.Name);
                if (target.Name is null)
                {
                    target = (profile.Name, profile.Executables, new Dictionary<uint, NipSetting>());
                    profiles.Add(target);
                }

                foreach (var setting in profile.Settings)
                {
                    target.Settings[setting.Id] = setting;
                }
            }

            static string X(string text) => System.Security.SecurityElement.Escape(text);
            return """<?xml version="1.0" encoding="utf-16"?><ArrayOfProfile>"""
                + string.Concat(profiles.Select(p => $"<Profile><ProfileName>{X(p.Name)}</ProfileName><Executeables>"
                    + string.Concat(p.Executables.Select(e => $"<string>{X(e)}</string>")) + "</Executeables><Settings>"
                    + string.Concat(p.Settings.Values.Select(s => $"<ProfileSetting><SettingNameInfo /><SettingID>{s.Id}</SettingID>"
                        + $"<SettingValue>{X(s.Value)}</SettingValue><ValueType>{s.ValueType}</ValueType></ProfileSetting>"))
                    + "</Settings></Profile>"))
                + "</ArrayOfProfile>";
        }
    }

    private static string NipWith(string cacheSize) => $"""
        <?xml version="1.0" encoding="utf-16"?>
        <ArrayOfProfile>
          <Profile>
            <ProfileName>Some Game</ProfileName>
            <Executeables><string>game.exe</string></Executeables>
            <Settings>
              <ProfileSetting><SettingNameInfo /><SettingID>11306135</SettingID><SettingValue>{cacheSize}</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
            </Settings>
          </Profile>
        </ArrayOfProfile>
        """;

    private const string EmptyNip = """<?xml version="1.0" encoding="utf-16"?><ArrayOfProfile />""";

    /// <summary>A registry-only Windows for per-user registry operations.</summary>
    private sealed class FakeRegistry : ISystemReader, IWindowsWriter
    {
        public Dictionary<string, (RegistryKind Kind, string Value)> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Build => 26200;

        public bool IsElevated => true;

        public UserContext User => new("S-1-5-21-1-1-1-1001", "PC-owner", "");

        public bool? HasBattery => false;

        public bool? ModernStandby => false;
        public bool? PolicyEdition => true;

        private static string Key(string hive, string path, string name) => $@"{hive}\{path}\{name}";

        public RegistryReading ReadRegistry(string hive, string path, string name) =>
            Values.TryGetValue(Key(hive, path, name), out var v) ? new RegistryReading(true, true, v.Kind, v.Value) : new RegistryReading(true, false, null, null);

        public ServiceReading ReadService(string name) => ServiceReading.Absent;

        public FeatureState ReadFeature(string name) => FeatureState.Absent;

        public FeatureState ReadTask(string path) => FeatureState.Absent;

        public void SetTaskEnabled(string path, bool enabled) => throw new NotSupportedException();

        public void SetTcpGlobal(string name, string value) => throw new NotSupportedException();

        public PowerReading ReadPower() => new(null, new HashSet<string>());

        public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => null;

        public void SetRegistry(string hive, string path, string name, RegistryKind kind, string value) => Values[Key(hive, path, name)] = (kind, value);

        public void DeleteRegistry(string hive, string path, string name) => Values.Remove(Key(hive, path, name));

        public void DeleteRegistryKeyIfEmpty(string hive, string path) { }

        public void SetServiceStart(string name, int start) => throw new NotSupportedException();

        public bool SetFeature(string name, bool enabled) => throw new NotSupportedException();

        public void CreatePowerScheme(string schemeGuid) => throw new NotSupportedException();

        public void ActivatePowerScheme(string schemeGuid) => throw new NotSupportedException();

        public void DeletePowerScheme(string schemeGuid) => throw new NotSupportedException();

        public void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue) => throw new NotSupportedException();
    }

    /// <summary>A PC for a setup; <paramref name="battery"/> is what Windows says about a system battery (<c>null</c>: unread).</summary>
    private (SetupContext Context, FakeWinget Winget, FakeNvidia Nvidia, SetupStore Store) Pc(bool? battery = false)
    {
        // D-3 (2026-12-17): Mesura no longer installs NVCleanstall, so the user installed it by hand before the setup; a test of the missing tool removes it.
        var winget = new FakeWinget { Installed = { "TechPowerUp.NVCleanstall" } };
        var nvidia = new FakeNvidia(winget);
        var store = new SetupStore(Path.Combine(_dir, "store"));
        var pc = new FakeRegistry();
        var context = new SetupContext(new AppInstallService(winget) { RecheckDelays = [] }, AppCatalog.Default, WindowsCatalog.Default, new WindowsConfigurator(pc, pc), store,
            nvidia, () => _now = _now.AddMinutes(1), ConfigBundle: null, Locate: _ => [], IsRunning: _ => false, ReadBattery: () => battery, NvidiaBackups: Vault());
        return (context, winget, nvidia, store);
    }

    private static PendingSetup Plan(params SetupStep[] steps) =>
        PendingSetup.Create("20261023T120000Z-setup", "2026-10-23T12:00:00Z", "recommended-gaming", "none", steps,
            new NvidiaTarget("NVIDIA GeForce RTX 4070", "560.94", "621.01", ["display-driver"], CleanInstall: false));

    private static PendingSetup Everything() => Plan(
        new SetupStep(StepKind.Runtimes, ["vcredist-2013-x64"]),
        new SetupStep(StepKind.Apps, ["brave"]),
        new SetupStep(StepKind.Windows, ["explorer.show-extensions"]),
        new SetupStep(StepKind.NvidiaBackup, []),
        new SetupStep(StepKind.NvidiaDriver, []),
        new SetupStep(StepKind.NvidiaRestore, []));

    [Fact]
    public void When_the_automated_route_starts_the_installer_the_step_waits_for_the_driver_and_nvcleanstall_is_not_launched_a_second_time()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(true, true, "NVCleanstall built the package and started NVIDIA's installer.");

        var sitting = SetupWorkflowRunner.Run(Everything(), context, null, CancellationToken.None);

        var step = sitting.Setup.Step(StepKind.NvidiaDriver)!;
        Assert.Equal(StepState.Waiting, step.State);
        Assert.Contains("started NVIDIA's installer", step.Detail, StringComparison.Ordinal);
        Assert.Contains("continues when it changes", step.Detail, StringComparison.Ordinal);
        Assert.Equal(0, nvidia.Launches); // the automated route opened NVCleanstall itself
        Assert.Equal("621.01", nvidia.AutomatedFor!.Latest);
        Assert.Equal([StepState.Done, StepState.Done, StepState.Done, StepState.Done, StepState.Waiting, StepState.Pending], sitting.Setup.Steps.Select(s => s.State));
    }

    private sealed class FakeRestorePoints(RestoreResult result, params RestorePointInfo[] existing) : IRestorePoints
    {
        public int Made { get; private set; }

        public RestoreResult TryCreate(string description)
        {
            Made++;
            return result;
        }

        public IReadOnlyList<RestorePointInfo> List() => existing;
    }

    private static NvPreflight PreflightFor(SetupContext context, FakeNvidia nvidia)
    {
        SetupWorkflowRunner.Run(Everything(), context, null, CancellationToken.None);
        return nvidia.Preflight!;
    }

    [Fact]
    public void The_first_part_of_the_gate_makes_a_restore_point_before_the_driver_step_and_reads_the_profile_backup_the_setup_made()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(true, false, "ready");
        var points = new FakeRestorePoints(new RestoreResult(RestoreFailure.None));

        var preflight = PreflightFor(context with { RestorePoints = points }, nvidia);

        Assert.Equal(1, points.Made);
        Assert.True(preflight.RestorePointOk);
        Assert.Equal("made just now", preflight.RestorePoint);
        Assert.True(preflight.ProfileBackupOk); // the backup step ran and finished before the driver step
        Assert.StartsWith("done", preflight.ProfileBackup, StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_skipping_a_second_point_in_24_hours_counts_only_when_a_recent_point_exists_and_it_is_named()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(true, false, "ready");
        var recent = new RestorePointInfo(7, "Mesura: before 3 changes", context.Clock().AddHours(-5));

        var skippedWithRecent = PreflightFor(context with { RestorePoints = new FakeRestorePoints(new RestoreResult(RestoreFailure.Skipped), recent) }, nvidia);
        Assert.True(skippedWithRecent.RestorePointOk);
        Assert.Contains("before 3 changes", skippedWithRecent.RestorePoint, StringComparison.Ordinal);

        var old = new RestorePointInfo(3, "old", context.Clock().AddDays(-3));
        Assert.False(PreflightFor(context with { RestorePoints = new FakeRestorePoints(new RestoreResult(RestoreFailure.Skipped), old) }, nvidia).RestorePointOk);
        Assert.False(PreflightFor(context with { RestorePoints = new FakeRestorePoints(new RestoreResult(RestoreFailure.ProtectionOff)) }, nvidia).RestorePointOk);
        Assert.False(PreflightFor(context, nvidia).RestorePointOk); // no restore point support in this context: not claimed
    }

    [Fact]
    public void When_the_automated_route_stops_part_way_nvcleanstall_is_left_open_and_the_step_waits_with_the_reason()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(true, false, "The tweak 'msi' wants the check box 'EnableMSI', which is not on the page. (page: Installation Tweaks)");

        var step = SetupWorkflowRunner.Run(Everything(), context, null, CancellationToken.None).Setup.Step(StepKind.NvidiaDriver)!;

        Assert.Equal(StepState.Waiting, step.State);
        Assert.Contains("automatic setup stopped", step.Detail, StringComparison.Ordinal);
        Assert.Contains("EnableMSI", step.Detail, StringComparison.Ordinal);
        Assert.Contains("Finish it in NVCleanstall", step.Detail, StringComparison.Ordinal);
        Assert.Equal(0, nvidia.Launches); // already open: not started again over the user's window
    }

    [Fact]
    public void When_the_automated_route_cannot_be_attempted_the_guided_route_starts_and_says_why()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(false, false, "Mesura isn't running as administrator, and NVCleanstall is.");

        var step = SetupWorkflowRunner.Run(Everything(), context, null, CancellationToken.None).Setup.Step(StepKind.NvidiaDriver)!;

        Assert.Equal(StepState.Waiting, step.State);
        Assert.Equal(1, nvidia.Launches);
        Assert.Contains("isn't running as administrator", step.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_setup_runs_in_order_waits_for_the_driver_continues_after_it_and_is_one_record()
    {
        var (context, winget, nvidia, store) = Pc();

        // First sitting: everything up to the driver, which waits for the user in NVCleanstall.
        var first = SetupWorkflowRunner.Run(Everything(), context, null, CancellationToken.None);
        Assert.Equal(["Microsoft.VCRedist.2013.x64", "Brave.Brave", "Orbmu2k.nvidiaProfileInspector"], winget.Ran);
        Assert.Equal([StepState.Done, StepState.Done, StepState.Done, StepState.Done, StepState.Waiting, StepState.Pending],
            first.Setup.Steps.Select(s => s.State));
        Assert.Equal(1, nvidia.Launches);
        Assert.Null(first.RecordError);
        Assert.NotNull(store.ReadPendingSetup());
        Assert.NotNull(store.RunFilePath(first.Setup.RunId, SetupWorkflowRunner.BackupFile));
        Assert.NotNull(SetupWorkflowRunner.Pending(store));

        // The user installed the driver; the profiles came back reset, as a clean install leaves them.
        nvidia.Profiles = EmptyNip;
        var finished = SetupWorkflowRunner.FinishDriver(SetupWorkflowRunner.Pending(store)!, context, "621.01", skipped: false);
        Assert.Equal(StepState.Done, finished.Setup.Step(StepKind.NvidiaDriver)!.State);
        Assert.Equal("621.01", finished.Setup.Step(StepKind.NvidiaDriver)!.Value);

        // Second sitting: only the restore runs; nothing is installed again; the backup is merged back and verified.
        var second = SetupWorkflowRunner.Run(finished.Setup, context, null, CancellationToken.None);
        Assert.Equal(3, winget.Ran.Count);
        Assert.Equal(StepState.Done, second.Setup.Step(StepKind.NvidiaRestore)!.State);
        Assert.Single(nvidia.Imported);
        Assert.Contains("10240", nvidia.Profiles, StringComparison.Ordinal);
        Assert.True(second.Setup.Finished);
        Assert.Null(store.ReadPendingSetup());

        // One record for the whole setup, with every step.
        var run = SetupRun.FromJson(store.ReadRunRecord(first.Setup.RunId)!);
        Assert.Equal("setup", run.Operation);
        Assert.Equal(3, run.Apps.Count); // the runtime, Brave and Profile Inspector; NVCleanstall was installed by hand (D-3)
        Assert.Single(run.WindowsSteps);
        Assert.Equal([StepKind.NvidiaBackup, StepKind.NvidiaDriver, StepKind.NvidiaRestore], run.SetupSteps.Select(s => s.Kind));
        Assert.All(run.SetupSteps, s => Assert.Equal(StepState.Done, s.State));
        Assert.Equal(RunStatus.Succeeded, RunFollowUp.Status(run));
    }

    [Fact]
    public void An_import_that_changed_nothing_fails_its_check()
    {
        var (context, _, nvidia, _) = Pc();
        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), context, null, CancellationToken.None);
        nvidia.Profiles = EmptyNip;
        nvidia.ImportIgnored = true; // NVIDIA Profile Inspector exits with 0 even when nothing was imported
        var done = SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", skipped: false);
        var restore = SetupWorkflowRunner.Run(done.Setup, context, null, CancellationToken.None).Setup.Step(StepKind.NvidiaRestore)!;
        Assert.Equal(StepState.Failed, restore.State);
        Assert.Contains("aren't in place", restore.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void No_customised_profiles_means_nothing_to_back_up_or_put_back()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Profiles = EmptyNip;
        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), context, null, CancellationToken.None);
        Assert.Equal(StepState.Skipped, waiting.Setup.Step(StepKind.NvidiaBackup)!.State);
        var skipped = SetupWorkflowRunner.FinishDriver(waiting.Setup, context, null, skipped: true);
        Assert.Equal(StepState.Skipped, skipped.Setup.Step(StepKind.NvidiaDriver)!.State);
        var end = SetupWorkflowRunner.Run(skipped.Setup, context, null, CancellationToken.None);
        Assert.Equal(StepState.Skipped, end.Setup.Step(StepKind.NvidiaRestore)!.State);
        Assert.Empty(nvidia.Imported);
        Assert.True(end.Setup.Finished);
    }

    [Fact]
    public void An_app_the_chosen_configuration_does_not_cover_installs_as_it_is_and_is_not_an_error()
    {
        // Mesura's own configuration covers only Brave and Spotify: 7-Zip and Notepad++ have none in it, so they are installed and nothing is set up.
        var (plain, winget, _, _) = Pc();
        var context = plain with { ConfigBundle = Mesura.Core.Config.ConfigDefaults.Bundle("2026-10-23T12:00:00Z") };
        var apps = PendingSetup.Create("20261023T140000Z-apps-install", "2026-10-23T14:00:00Z", null, "defaults", [new SetupStep(StepKind.Apps, ["sevenzip", "notepadpp"])], null);
        var sitting = SetupWorkflowRunner.Run(apps, context, null, CancellationToken.None, operation: "apps-install", persist: false);
        Assert.Equal(["7zip.7zip", "Notepad++.Notepad++"], winget.Ran);
        Assert.Equal(StepState.Done, sitting.Setup.Step(StepKind.Apps)!.State);
        Assert.Empty(sitting.Run.Config);
        Assert.Empty(sitting.KeptSettings);
        Assert.Equal(RunStatus.Succeeded, RunFollowUp.Status(sitting.Run));
    }

    /// <summary>An unfinished setup this build can't read (a newer Mesura's, a damaged one) isn't offered, and a new setup is about to take its place: it is kept beside it first.</summary>
    [Theory]
    [InlineData("""{ "kind": "Mesura.PendingSetup", "schemaVersion": 99 }""")]
    [InlineData("{ half")]
    public void A_new_setup_never_writes_over_an_unfinished_one_it_cannot_read(string earlier)
    {
        var (context, _, _, store) = Pc();
        store.WritePendingSetup(earlier);

        var sitting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaDriver, [])), context, null, CancellationToken.None);

        Assert.Null(sitting.SaveError);
        Assert.NotNull(SetupWorkflowRunner.Pending(store));
        Assert.Equal(earlier, File.ReadAllText(Assert.Single(Directory.EnumerateFiles(store.Root, "pending-setup.unreadable-*.json"))));
    }

    [Fact]
    public void A_setup_does_not_start_while_the_unfinished_one_cannot_even_be_kept()
    {
        var (context, winget, _, store) = Pc();
        store.WritePendingSetup("{ half");
        using (File.Open(Path.Combine(store.Root, "pending-setup.json"), FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            var sitting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.Apps, ["brave"])), context, null, CancellationToken.None);
            Assert.NotNull(sitting.SaveError);
        }

        Assert.Empty(winget.Ran);
        Assert.Equal("{ half", store.ReadPendingSetup());
    }

    [Fact]
    public void An_install_from_apps_leaves_an_unfinished_setup_as_it_was()
    {
        var (context, winget, _, store) = Pc();
        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaDriver, [])), context, null, CancellationToken.None);
        var before = store.ReadPendingSetup();
        Assert.NotNull(before);

        var apps = PendingSetup.Create("20261023T130000Z-apps-install", "2026-10-23T13:00:00Z", null, "none", [new SetupStep(StepKind.Apps, ["sevenzip"])], null);
        var sitting = SetupWorkflowRunner.Run(apps, context, null, CancellationToken.None, operation: "apps-install", persist: false);
        Assert.Contains("7zip.7zip", winget.Ran);
        Assert.Equal(before, store.ReadPendingSetup());
        Assert.Equal("apps-install", SetupRun.FromJson(store.ReadRunRecord(sitting.Run.Id)!).Operation);
        Assert.Equal(StepState.Waiting, SetupWorkflowRunner.Pending(store)!.Step(StepKind.NvidiaDriver)!.State);
        _ = waiting;
    }

    [Fact]
    public void A_cancelled_step_stays_to_do_and_runs_again_without_repeating_what_finished()
    {
        var (context, winget, _, store) = Pc();
        using var cancel = new CancellationTokenSource();
        winget.OnInstall = id =>
        {
            if (id == "Microsoft.VCRedist.2013.x64")
            {
                cancel.Cancel(); // the user cancels while the first runtime installs
            }
        };
        var setup = Plan(new SetupStep(StepKind.Runtimes, ["vcredist-2013-x64", "vcredist-2013-x86"]), new SetupStep(StepKind.Apps, ["brave"]));
        var stopped = SetupWorkflowRunner.Run(setup, context, null, cancel.Token);
        Assert.Equal(StepState.Pending, stopped.Setup.Step(StepKind.Runtimes)!.State);
        Assert.Equal(StepState.Pending, stopped.Setup.Step(StepKind.Apps)!.State);
        Assert.NotNull(store.ReadPendingSetup());

        winget.OnInstall = null;
        var resumed = SetupWorkflowRunner.Run(SetupWorkflowRunner.Pending(store)!, context, null, CancellationToken.None);
        Assert.True(resumed.Setup.Finished);
        Assert.Equal(["Microsoft.VCRedist.2013.x64", "Microsoft.VCRedist.2013.x86", "Brave.Brave"], winget.Ran);
        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.All(run.Apps, a => Assert.True(a.Status is InstallStatus.Succeeded or InstallStatus.AlreadyInstalled, a.AppId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_backup_keeps_nvcleanstall_closed_and_the_restore_says_why(bool tooOld)
    {
        var (context, winget, nvidia, _) = Pc();
        if (tooOld)
        {
            nvidia.InspectorVersion = new Version(3, 0, 1, 16); // can't import without replacing profiles
        }
        else
        {
            nvidia.ExportError = "NVIDIA Profile Inspector didn't start: The requested operation requires elevation.";
        }

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Failed, end.Step(StepKind.NvidiaBackup)!.State);
        Assert.Equal(StepState.Failed, end.Step(StepKind.NvidiaDriver)!.State);
        Assert.Contains("NVCleanstall wasn't opened", end.Step(StepKind.NvidiaDriver)!.Detail, StringComparison.Ordinal);
        Assert.Equal(StepState.Skipped, end.Step(StepKind.NvidiaRestore)!.State);
        Assert.Equal(0, nvidia.Launches);
        Assert.DoesNotContain("TechPowerUp.NVCleanstall", winget.Ran);
        Assert.True(end.Finished);
    }

    [Fact]
    public void An_old_profile_inspector_is_updated_by_the_setup_itself_and_the_backup_goes_on()
    {
        var (context, winget, nvidia, _) = Pc();
        nvidia.InspectorVersion = new Version(3, 0, 1, 16); // can't import without replacing profiles
        winget.OnUpgrade = () => nvidia.InspectorVersion = new Version(3, 0, 2, 3);

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, [])), context, null, CancellationToken.None).Setup;

        Assert.Contains("upgrade Orbmu2k.nvidiaProfileInspector", winget.Ran);
        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaBackup)!.State); // the user never had to do anything
    }

    [Fact]
    public void Without_nvcleanstall_the_driver_step_stops_says_where_to_get_it_and_installs_nothing()
    {
        // Product quality, D-3: winget's NVCleanstall package points at a download TechPowerUp no longer serves, so the catalog makes it a manual entry. The backup
        // still runs (it is useful on its own); the driver step neither runs winget for NVCleanstall nor opens anything, and says why and where to get it.
        var (context, winget, nvidia, _) = Pc();
        winget.Installed.Remove("TechPowerUp.NVCleanstall");
        nvidia.Automation = new NvAutomationOutcome(true, true, "must not be reached");

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, [])), context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaBackup)!.State);
        var driver = end.Step(StepKind.NvidiaDriver)!;
        Assert.Equal(StepState.Failed, driver.State);
        Assert.Contains("NVCleanstall isn't installed", driver.Detail, StringComparison.Ordinal);
        Assert.Contains("the driver wasn't changed", driver.Detail, StringComparison.Ordinal);
        Assert.Contains("https://www.techpowerup.com/download/techpowerup-nvcleanstall/", driver.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("TechPowerUp.NVCleanstall", winget.Ran);
        Assert.Null(nvidia.AutomatedFor);
        Assert.Equal(0, nvidia.Launches);
    }

    [Fact]
    public void A_half_written_export_is_a_failed_backup_that_blocks_the_driver_and_the_import_and_is_never_called_backed_up()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(true, true, "must not be reached");
        var whole = Encoding.Unicode.GetBytes(NipWith("10240"));
        nvidia.ExportBytes = [0xFF, 0xFE, .. whole.AsSpan(0, whole.Length / 2).ToArray()]; // cut in the middle: the tool died while writing

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []), new SetupStep(StepKind.NvidiaProfile, []),
            new SetupStep(StepKind.NvidiaRestore, [])), context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Failed, end.Step(StepKind.NvidiaBackup)!.State);
        Assert.Null(end.Step(StepKind.NvidiaBackup)!.Value); // no file is named as the backup
        Assert.Equal(StepState.Failed, end.Step(StepKind.NvidiaDriver)!.State);
        Assert.Null(nvidia.AutomatedFor); // the automated route never started: no NVCleanstall, no download, no Install
        Assert.Equal(StepState.Failed, end.Step(StepKind.NvidiaProfile)!.State);
        Assert.Contains("no profile was imported", end.Step(StepKind.NvidiaProfile)!.Detail, StringComparison.Ordinal);
        Assert.Empty(nvidia.Imported);
    }

    [Fact]
    public void The_install_gate_counts_a_read_empty_list_as_nothing_to_lose_but_not_a_failed_or_unrun_backup()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Automation = new NvAutomationOutcome(true, false, "ready");
        nvidia.Profiles = EmptyNip; // read, and nothing customised

        var preflight = PreflightFor(context, nvidia);
        Assert.True(preflight.ProfileBackupOk);
        Assert.StartsWith("nothing to back up", preflight.ProfileBackup, StringComparison.Ordinal);

        var (failed, _, brokenNvidia, _) = Pc();
        brokenNvidia.Automation = new NvAutomationOutcome(true, false, "ready");
        brokenNvidia.ExportError = "NVIDIA Profile Inspector didn't start: The requested operation requires elevation.";
        var blocked = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, [])), failed, null, CancellationToken.None);
        Assert.Null(brokenNvidia.Preflight); // the driver step never asked: the backup failed first
        Assert.Equal(StepState.Failed, blocked.Setup.Step(StepKind.NvidiaDriver)!.State);
    }

    [Fact]
    public void A_backup_that_is_there_is_named_and_reads_back_as_exported()
    {
        var (context, _, nvidia, _) = Pc();

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, [])), context, null, CancellationToken.None);

        var step = end.Setup.Step(StepKind.NvidiaBackup)!;
        Assert.Equal(StepState.Done, step.State);
        var path = context.Store.RunFilePath(end.Setup.RunId, step.Value!)!;
        Assert.Equal([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(nvidia.Profiles)], File.ReadAllBytes(path));
    }

    [Fact]
    public void A_runtime_whose_state_cant_be_read_is_not_installed_blind()
    {
        var winget = new FakeWinget();
        var store = new SetupStore(Path.Combine(_dir, "store"));
        var installer = new AppInstallService(winget, new Dictionary<string, Func<InstallState>>
        {
            ["vcredist-2013-x64"] = () => InstallState.Unknown,
            ["vcredist-2013-x86"] = () => InstallState.NotInstalled,
        });
        var context = new SetupContext(installer, AppCatalog.Default, WindowsCatalog.Default, null, store, new FakeNvidia(winget), () => _now, null);

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.Runtimes, ["vcredist-2013-x64", "vcredist-2013-x86"])), context, null, CancellationToken.None);

        Assert.Equal(["Microsoft.VCRedist.2013.x86"], winget.Ran);
        Assert.Equal(StepState.Failed, end.Setup.Step(StepKind.Runtimes)!.State);
        Assert.Contains(end.Run.Apps, a => a.AppId == "vcredist-2013-x64" && a.Status == InstallStatus.Failed && a.Detail.Contains("couldn't be read", StringComparison.Ordinal));
    }

    [Fact]
    public void An_app_installed_before_a_cancel_is_still_set_up()
    {
        var winget = new FakeWinget();
        var nvidia = new FakeNvidia(winget);
        var store = new SetupStore(Path.Combine(_dir, "store"));
        var prefs = Path.Combine(_dir, "Brave", "Preferences");
        using var cancel = new CancellationTokenSource();
        winget.OnInstall = id =>
        {
            if (id == "Spotify.Spotify")
            {
                cancel.Cancel(); // Brave is installed; the user cancels while Spotify installs
            }
        };
        var context = new SetupContext(new AppInstallService(winget), AppCatalog.Default, WindowsCatalog.Default, null, store, nvidia, () => _now,
            Mesura.Core.Config.ConfigDefaults.Bundle("2026-10-23T12:00:00Z"),
            Locate: port => port.Id == "brave" ? [new Mesura.Setup.Windows.Config.LocatedConfigFile("main", Mesura.Core.Config.Format.Json, prefs, File.Exists(prefs))] : [],
            IsRunning: _ => false);

        // Brave's first start would create its file; it exists here so the set-up can write it.
        Directory.CreateDirectory(Path.GetDirectoryName(prefs)!);
        winget.OnInstall += id =>
        {
            if (id == "Brave.Brave")
            {
                File.WriteAllText(prefs, "{}");
            }
        };

        var stopped = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.Apps, ["brave", "spotify"])), context, null, cancel.Token);

        Assert.Equal(StepState.Pending, stopped.Setup.Step(StepKind.Apps)!.State);
        var brave = Assert.Single(stopped.Run.Config);
        Assert.Equal("brave", brave.PortId);
        Assert.Equal(ConfigImportStatus.Applied, brave.Status);
    }

    /// <summary>S-06: the app its own installer started meanwhile can write its old settings back, so the set-up isn't confirmed and the step isn't done.</summary>
    [Fact]
    public void An_app_that_starts_while_it_is_being_set_up_leaves_the_step_partly_done()
    {
        var winget = new FakeWinget();
        var store = new SetupStore(Path.Combine(_dir, "store"));
        var prefs = Path.Combine(_dir, "Brave", "Preferences");
        Directory.CreateDirectory(Path.GetDirectoryName(prefs)!);
        winget.OnInstall = _ => File.WriteAllText(prefs, "{}");
        var looks = 0;
        var context = new SetupContext(new AppInstallService(winget), AppCatalog.Default, WindowsCatalog.Default, null, store, new FakeNvidia(winget), () => _now,
            Mesura.Core.Config.ConfigDefaults.Bundle("2026-10-23T12:00:00Z"),
            Locate: port => port.Id == "brave" ? [new Mesura.Setup.Windows.Config.LocatedConfigFile("main", Mesura.Core.Config.Format.Json, prefs, File.Exists(prefs))] : [],
            IsRunning: _ => looks++ > 0);

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.Apps, ["brave"])), context, null, CancellationToken.None);

        Assert.True(Assert.Single(end.Run.Config).NotConfirmed);
        Assert.Equal(StepState.Partial, end.Setup.Step(StepKind.Apps)!.State);
        Assert.False(end.Run.Ok);
    }

    /// <summary>
    /// Product quality Phase 1 (D-5), replacing the test that pinned a discarded step as "skipped" (which <see cref="SetupRun.ChangedNothing"/> and Activity
    /// then read as done): a step the user discarded is "stopped by you", not done and not "nothing to do", and the run says so as a whole.
    /// </summary>
    [Fact]
    public void Discarding_a_setup_that_waited_records_the_waiting_step_as_stopped_by_the_user_never_as_done()
    {
        var (context, _, _, store) = Pc();
        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaDriver, [])), context, null, CancellationToken.None);
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(SetupRun.FromJson(store.ReadRunRecord(waiting.Setup.RunId)!)));

        SetupWorkflowRunner.Discard(store);

        Assert.Null(store.ReadPendingSetup());
        var run = SetupRun.FromJson(store.ReadRunRecord(waiting.Setup.RunId)!);
        var step = Assert.Single(run.SetupSteps);
        Assert.Equal(StepState.Stopped, step.State);
        Assert.False(step.Ok);
        Assert.Contains("discarded", step.Detail, StringComparison.Ordinal);
        Assert.False(run.ChangedNothing);
        Assert.Equal(RunStatus.Stopped, RunFollowUp.Status(run));
        Assert.Equal("stopped", StepWords.Run(RunFollowUp.Status(run)));
        Assert.Equal(FollowUpKind.Stopped, Assert.Single(RunFollowUp.For(run, id => id)).Kind);
    }

    [Fact]
    public void Discarding_after_some_steps_succeeded_keeps_what_they_did_and_names_every_step_left_as_stopped()
    {
        var (context, _, _, store) = Pc();
        var setup = Plan(new SetupStep(StepKind.Apps, ["brave"]), new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, []));
        var first = SetupWorkflowRunner.Run(setup, context, null, CancellationToken.None);
        Assert.Equal(StepState.Waiting, first.Setup.Step(StepKind.NvidiaDriver)!.State);

        SetupWorkflowRunner.Discard(store);

        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.Equal(InstallStatus.Succeeded, run.Apps.Single(a => a.AppId == "brave").Status);         // what was done stays recorded as done
        Assert.Equal(StepState.Done, run.SetupSteps.Single(s => s.Kind == StepKind.NvidiaBackup).State);
        Assert.Equal(StepState.Stopped, run.SetupSteps.Single(s => s.Kind == StepKind.NvidiaDriver).State);  // waiting when discarded
        Assert.Equal(StepState.Stopped, run.SetupSteps.Single(s => s.Kind == StepKind.NvidiaRestore).State); // never started, still named
        Assert.Equal(RunStatus.Stopped, RunFollowUp.Status(run));
        Assert.Equal(2, RunFollowUp.For(run, id => id).Count(f => f.Kind == FollowUpKind.Stopped));
    }

    [Fact]
    public void Discarding_a_setup_whose_steps_failed_still_needs_attention_first()
    {
        var (context, winget, _, store) = Pc();
        winget.Exit["Brave.Brave"] = unchecked((int)0x8A150101);
        var setup = Plan(new SetupStep(StepKind.Apps, ["brave"]), new SetupStep(StepKind.NvidiaDriver, []));
        SetupWorkflowRunner.Run(setup, context, null, CancellationToken.None);

        SetupWorkflowRunner.Discard(store);

        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.Equal(StepState.Stopped, run.SetupSteps.Single(s => s.Kind == StepKind.NvidiaDriver).State);
        Assert.Equal(RunStatus.NeedsAttention, RunFollowUp.Status(run)); // a failure outranks the stop: it is the one that needs the user
    }

    [Fact]
    public void A_cancelled_sitting_is_recorded_as_unfinished_and_the_resumed_setup_replaces_the_mark_with_the_steps_outcome()
    {
        var (context, winget, _, store) = Pc();
        using var cancel = new CancellationTokenSource();
        winget.OnInstall = id =>
        {
            if (id == "Microsoft.VCRedist.2013.x64")
            {
                cancel.Cancel();
            }
        };
        var setup = Plan(new SetupStep(StepKind.Runtimes, ["vcredist-2013-x64", "vcredist-2013-x86"]), new SetupStep(StepKind.Apps, ["brave"]));

        SetupWorkflowRunner.Run(setup, context, null, cancel.Token);

        var stopped = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.Equal(StepState.Pending, stopped.SetupSteps.Single(s => s.Kind == StepKind.Runtimes).State);
        Assert.NotEqual(RunStatus.Succeeded, RunFollowUp.Status(stopped)); // Activity never says "Done" for a sitting the user stopped
        Assert.NotNull(store.ReadPendingSetup());

        winget.OnInstall = null;
        var resumed = SetupWorkflowRunner.Run(SetupWorkflowRunner.Pending(store)!, context, null, CancellationToken.None);

        Assert.True(resumed.Setup.Finished);
        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.Equal(StepState.Done, run.SetupSteps.Single(s => s.Kind == StepKind.Runtimes).State);
        Assert.Equal(RunStatus.Succeeded, RunFollowUp.Status(run));
    }

    [Fact]
    public void A_sitting_cancelled_before_it_did_anything_leaves_no_record()
    {
        var (context, winget, _, store) = Pc();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.Apps, ["brave"])), context, null, cancel.Token);

        Assert.Empty(winget.Ran);
        Assert.Empty(store.ListRuns());
    }

    [Fact]
    public void An_apps_step_where_some_apps_installed_and_one_failed_is_partly_done_not_failed_and_not_done()
    {
        var (context, winget, _, store) = Pc();
        winget.Exit["Spotify.Spotify"] = unchecked((int)0x8A150101);
        var setup = Plan(new SetupStep(StepKind.Apps, ["brave", "spotify"]));

        var sitting = SetupWorkflowRunner.Run(setup, context, null, CancellationToken.None);

        var step = sitting.Setup.Step(StepKind.Apps)!;
        Assert.Equal(StepState.Partial, step.State);
        Assert.Contains("1 app(s) installed", step.Detail, StringComparison.Ordinal);
        Assert.Contains("1 failed", step.Detail, StringComparison.Ordinal);
        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.Equal(InstallStatus.Succeeded, run.Apps.Single(a => a.AppId == "brave").Status);
        Assert.Equal(InstallStatus.Failed, run.Apps.Single(a => a.AppId == "spotify").Status);
        Assert.Equal(RunStatus.NeedsAttention, RunFollowUp.Status(run));
    }

    [Fact]
    public void An_apps_step_where_every_app_failed_is_failed()
    {
        var (context, winget, _, _) = Pc();
        winget.Exit["Brave.Brave"] = unchecked((int)0x8A150101);

        var sitting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.Apps, ["brave"])), context, null, CancellationToken.None);

        Assert.Equal(StepState.Failed, sitting.Setup.Step(StepKind.Apps)!.State);
    }

    [Fact]
    public void An_install_winget_called_successful_that_is_not_found_afterwards_is_not_confirmed_and_the_step_is_not_done()
    {
        var (context, winget, _, store) = Pc();
        winget.NeverRegisters.Add("Spotify.Spotify");
        var setup = Plan(new SetupStep(StepKind.Apps, ["brave", "spotify"]));

        var sitting = SetupWorkflowRunner.Run(setup, context, null, CancellationToken.None);

        Assert.Equal(StepState.Partial, sitting.Setup.Step(StepKind.Apps)!.State);
        Assert.Contains("1 not confirmed", sitting.Setup.Step(StepKind.Apps)!.Detail, StringComparison.Ordinal);
        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        var spotify = run.Apps.Single(a => a.AppId == "spotify");
        Assert.Equal(InstallStatus.NotConfirmed, spotify.Status);
        Assert.NotEqual(RunStatus.Succeeded, RunFollowUp.Status(run));
        Assert.Equal("not confirmed", StepWords.Install(spotify.Status));
    }

    [Fact]
    public void An_apps_step_where_one_app_could_not_be_started_here_counts_it_with_the_apps_to_install_by_hand_and_the_run_waits_on_the_user()
    {
        // D-106 / S0-07: Spotify's installer refuses administrator rights and every program here gets them, so nothing is started for it.
        var (context, winget, _, store) = Pc();
        winget.SeesAdministrator = true;
        var setup = Plan(new SetupStep(StepKind.Apps, ["brave", "spotify"]));

        var sitting = SetupWorkflowRunner.Run(setup, context, null, CancellationToken.None);

        var step = sitting.Setup.Step(StepKind.Apps)!;
        Assert.Equal(StepState.Done, step.State);
        Assert.Contains("1 app(s) installed", step.Detail, StringComparison.Ordinal);
        Assert.Contains("1 to install by hand", step.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("failed", step.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("Spotify.Spotify", winget.Ran);
        var run = SetupRun.FromJson(store.ReadRunRecord(setup.RunId)!);
        Assert.Equal(InstallStatus.Blocked, run.Apps.Single(a => a.AppId == "spotify").Status);
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(run));
    }

    private static PendingSetup NvidiaPlan(string runId) => PendingSetup.Create(runId, "2026-10-24T12:00:00Z", null, "none",
        [new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []), new SetupStep(StepKind.NvidiaRestore, []),
         new SetupStep(StepKind.NvidiaProfile, [])],
        NvidiaTarget.From("NVIDIA GeForce RTX 3080", "560.94", "621.01", NvidiaDriverConfig.Default));

    /// <summary>The value the driver holds for a setting of the Base Profile, as the stand-in tool exports it.</summary>
    private static string? BaseValue(FakeNvidia nvidia, uint id) =>
        NipFile.Parse(nvidia.Profiles).FirstOrDefault(p => p.IsGlobal)?.Settings.FirstOrDefault(s => s.Id == id)?.Value;

    private const uint PowerMode = MesuraNvidiaProfile.PowerManagementMode;
    private const uint VrrState = 0x1094F1F7;

    [Fact]
    public void After_the_driver_mesuras_profile_is_merged_in_over_the_restored_profiles_unchanged_on_a_desktop_and_checked()
    {
        var (context, _, nvidia, store) = Pc(battery: false);
        var plan = NvidiaPlan("20261024T120000Z-setup");
        var waiting = SetupWorkflowRunner.Run(plan, context, null, CancellationToken.None);
        nvidia.Profiles = EmptyNip; // the clean install reset the profiles
        var done = SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", skipped: false);

        // The stand-in tool merges what it is given: the backup first, then Mesura's profile, as it is on a desktop.
        var end = SetupWorkflowRunner.Run(done.Setup, context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaRestore)!.State);
        var import = end.Step(StepKind.NvidiaProfile)!;
        Assert.Equal(StepState.Done, import.State);
        Assert.Equal(NvidiaProfiles.Designated.Id, import.Value);
        Assert.Equal(2, nvidia.Imported.Count);
        Assert.EndsWith(NvidiaProfiles.Designated.FileName, nvidia.Imported[1], StringComparison.Ordinal);

        Assert.Equal(NvidiaProfiles.Designated.Bytes(), File.ReadAllBytes(store.RunFilePath(plan.RunId, NvidiaProfiles.Designated.FileName)!));
        Assert.Equal("1", BaseValue(nvidia, PowerMode));
        Assert.Equal("2", BaseValue(nvidia, VrrState));
        Assert.Equal("2", BaseValue(nvidia, 0x1194F158)); // Enable G-SYNC globally: full screen and windowed
        Assert.Contains("10240", nvidia.Profiles, StringComparison.Ordinal); // the user's own game profile is still there
        Assert.Contains("unchanged", import.Detail, StringComparison.Ordinal);

        var record = Assert.Single(SetupRun.FromJson(store.ReadRunRecord(plan.RunId)!).SetupSteps, s => s.Kind == StepKind.NvidiaProfile);
        Assert.Equal(StepState.Done, record.State);
        Assert.Empty(record.Adjustments ?? []);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void On_a_laptop_or_an_unread_battery_the_power_setting_is_left_out_and_the_rest_imported(bool? battery)
    {
        var (context, _, nvidia, store) = Pc(battery);
        var plan = NvidiaPlan("20261024T110000Z-setup");
        var waiting = SetupWorkflowRunner.Run(plan, context, null, CancellationToken.None);
        nvidia.Profiles = EmptyNip;
        var end = SetupWorkflowRunner.Run(SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", false).Setup, context, null, CancellationToken.None).Setup;

        var import = end.Step(StepKind.NvidiaProfile)!;
        Assert.Equal(StepState.Done, import.State);
        Assert.EndsWith(NvidiaProfiles.Designated.AdjustedFileName, nvidia.Imported[1], StringComparison.Ordinal);
        Assert.Null(BaseValue(nvidia, PowerMode));
        Assert.Equal("2", BaseValue(nvidia, VrrState));
        Assert.Contains("left out", import.Detail, StringComparison.Ordinal);

        var record = Assert.Single(SetupRun.FromJson(store.ReadRunRecord(plan.RunId)!).SetupSteps, s => s.Kind == StepKind.NvidiaProfile);
        var adjustment = Assert.Single(record.Adjustments!);
        Assert.Equal(("Power management mode", null), (adjustment.Setting, adjustment.Imported));
    }

    [Fact]
    public void With_no_new_driver_needed_the_profile_is_still_put_back_imported_and_checked()
    {
        var (context, _, nvidia, store) = Pc(battery: false);
        var plan = NvidiaPlan("20261024T140000Z-setup");
        var waiting = SetupWorkflowRunner.Run(plan, context, null, CancellationToken.None);
        Assert.Equal(StepState.Waiting, waiting.Setup.Step(StepKind.NvidiaDriver)!.State);

        var skipped = SetupWorkflowRunner.FinishDriver(waiting.Setup, context, null, skipped: true);
        var end = SetupWorkflowRunner.Run(skipped.Setup, context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Skipped, end.Step(StepKind.NvidiaDriver)!.State);
        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaRestore)!.State);
        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaProfile)!.State);
        Assert.Equal("1", BaseValue(nvidia, PowerMode));
        Assert.Null(store.ReadPendingSetup());
    }

    [Fact]
    public void A_power_mode_the_user_already_chose_stays_when_the_profile_leaves_it_out_on_a_laptop()
    {
        // The user's own Base Profile holds Power management mode 4 (prefer minimum); the clean install resets it, the restore puts it back.
        var (context, _, nvidia, _) = Pc(battery: true);
        nvidia.Profiles = """
            <?xml version="1.0" encoding="utf-16"?>
            <ArrayOfProfile><Profile><ProfileName>Base Profile</ProfileName><Executeables /><Settings>
              <ProfileSetting><SettingNameInfo /><SettingID>274197361</SettingID><SettingValue>4</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
            </Settings></Profile></ArrayOfProfile>
            """;
        var waiting = SetupWorkflowRunner.Run(NvidiaPlan("20261024T150000Z-setup"), context, null, CancellationToken.None);
        nvidia.Profiles = EmptyNip;
        var end = SetupWorkflowRunner.Run(SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", false).Setup, context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaProfile)!.State);
        Assert.Equal("4", BaseValue(nvidia, PowerMode));
        Assert.Equal("2", BaseValue(nvidia, VrrState));
    }

    [Fact]
    public void A_setting_the_driver_doesnt_take_fails_the_import_by_name()
    {
        var (context, _, nvidia, _) = Pc(battery: false);
        var waiting = SetupWorkflowRunner.Run(NvidiaPlan("20261024T160000Z-setup"), context, null, CancellationToken.None);

        // Nothing of the import reaches the driver, as when NVIDIA Profile Inspector skips settings the driver doesn't know.
        nvidia.ImportIgnored = true;
        var end = SetupWorkflowRunner.Run(SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", false).Setup, context, null, CancellationToken.None).Setup;

        var import = end.Step(StepKind.NvidiaProfile)!;
        Assert.Equal(StepState.Failed, import.State);
        Assert.Contains("3 setting(s) aren't in place after the import", import.Detail, StringComparison.Ordinal);
        Assert.Contains("0x1057EB71", import.Detail, StringComparison.Ordinal);
        Assert.Contains("may not know a setting", import.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void The_profile_imports_check_reads_the_driver_through_the_trusted_route_so_a_forged_user_token_export_cannot_confirm_it()
    {
        var (context, _, nvidia, _) = Pc(battery: false);
        var waiting = SetupWorkflowRunner.Run(NvidiaPlan("20261024T160000Z-setup"), context, null, CancellationToken.None);
        nvidia.ImportIgnored = true;
        nvidia.UserTokenForgery = NipFile.Decode(NvidiaProfiles.Designated.Bytes()); // a file that holds every setting of Mesura's profile, written by a user's program

        var end = SetupWorkflowRunner.Run(SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", false).Setup, context, null, CancellationToken.None).Setup;

        var import = end.Step(StepKind.NvidiaProfile)!;
        Assert.Equal(StepState.Failed, import.State);
        Assert.Contains("aren't in place after the import", import.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void No_profile_in_the_configuration_is_a_failure_to_fix_not_a_silent_skip()
    {
        var (context, _, nvidia, _) = Pc();
        var plan = PendingSetup.Create("20261024T130000Z-setup", "2026-10-24T13:00:00Z", null, "none",
            [new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []), new SetupStep(StepKind.NvidiaProfile, [])],
            NvidiaTarget.From("NVIDIA GeForce RTX 3080", "560.94", null, NvidiaDriverConfig.Default with { Profile = null }));
        var waiting = SetupWorkflowRunner.Run(plan, context, null, CancellationToken.None);
        var end = SetupWorkflowRunner.Run(SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", false).Setup, context, null, CancellationToken.None).Setup;

        var import = end.Step(StepKind.NvidiaProfile)!;
        Assert.Equal(StepState.Failed, import.State);
        Assert.Contains("names no NVIDIA profile", import.Detail, StringComparison.Ordinal);
        Assert.Empty(nvidia.Imported); // nothing was imported, and nothing pretends it was
    }

    [Fact]
    public void The_store_keeps_the_unfinished_setup_and_a_runs_files_by_plain_names_only()
    {
        var store = new SetupStore(Path.Combine(_dir, "store"));
        Assert.Null(store.ReadPendingSetup());
        store.WritePendingSetup("{}");
        Assert.Equal("{}", store.ReadPendingSetup());
        store.ClearPendingSetup();
        Assert.Null(store.ReadPendingSetup());
        store.ClearPendingSetup(); // clearing twice is fine

        var path = store.KeepRunFile("20261023T120000Z-setup", "backup.nip", [1, 2, 3]);
        Assert.Equal(path, store.RunFilePath("20261023T120000Z-setup", "backup.nip"));
        Assert.Null(store.RunFilePath("20261023T120000Z-setup", "other.nip"));
        Assert.Throws<ArgumentException>(() => store.KeepRunFile("20261023T120000Z-setup", @"..\escape.nip", [1]));
    }

    // OD-1 / Q-1 boundary (2026-12-12, docs/graphics-1.0.md §8.1): what the restore really carries. NVIDIA Profile Inspector's -exportCustomized writes every profile
    // with a user-set value, game profiles included, with their programs; the restore merge-imports that export as it is. So a game's own power management mode and
    // maximum pre-rendered frames, when the user had set them, go back into the driver. Mesura picks none of these values: they are the user's own, from before.
    private const string GameValuesNip = """
        <?xml version="1.0" encoding="utf-16"?>
        <ArrayOfProfile>
          <Profile>
            <ProfileName>Base Profile</ProfileName>
            <Executeables />
            <Settings>
              <ProfileSetting><SettingNameInfo /><SettingID>274197361</SettingID><SettingValue>0</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
            </Settings>
          </Profile>
          <Profile>
            <ProfileName>Some Game</ProfileName>
            <Executeables><string>game.exe</string></Executeables>
            <Settings>
              <ProfileSetting><SettingNameInfo /><SettingID>274197361</SettingID><SettingValue>1</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
              <ProfileSetting><SettingNameInfo /><SettingID>8102046</SettingID><SettingValue>1</SettingValue><ValueType>Dword</ValueType></ProfileSetting>
            </Settings>
          </Profile>
        </ArrayOfProfile>
        """;

    [Fact]
    public void The_restore_puts_back_the_users_game_profiles_with_their_own_power_mode_and_pre_rendered_frames_unfiltered_and_checks_them()
    {
        var (context, _, nvidia, store) = Pc();
        nvidia.Profiles = GameValuesNip;
        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), context, null, CancellationToken.None);
        var kept = store.RunFilePath(waiting.Setup.RunId, SetupWorkflowRunner.BackupFile)!;
        var exported = File.ReadAllBytes(kept);

        nvidia.Profiles = EmptyNip; // a clean driver install left no customised profile
        var done = SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", skipped: false);
        var end = SetupWorkflowRunner.Run(done.Setup, context, null, CancellationToken.None);

        Assert.Equal(StepState.Done, end.Setup.Step(StepKind.NvidiaRestore)!.State);
        var imported = Assert.Single(nvidia.Imported);
        Assert.Equal(exported, File.ReadAllBytes(imported)); // the export as it was taken: no profile or setting is left out
        var game = Assert.Single(NipFile.Parse(nvidia.Profiles), p => p.Name == "Some Game");
        Assert.False(game.IsGlobal);
        Assert.Equal(["game.exe"], game.Executables);
        Assert.Contains(game.Settings, s => s.Id == 0x1057EB71 && s.Value == "1"); // the game's own power management mode
        Assert.Contains(game.Settings, s => s.Id == 0x007BA09E && s.Value == "1"); // the game's own maximum pre-rendered frames (Low Latency)
    }

    // ---- 2026-12-12: the backup the restore imports is kept where only administrators can change it, and checked before NVIDIA Profile Inspector starts ----

    /// <summary>A setup that backed up <paramref name="profiles"/>, then waited for the driver, which reset the profiles: ready for the restore's sitting.</summary>
    private (SetupContext Context, FakeNvidia Nvidia, SetupStore Store, PendingSetup Ready) BackedUpAndDriverDone(string profiles)
    {
        var (context, _, nvidia, store) = Pc();
        nvidia.Profiles = profiles;
        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), context, null, CancellationToken.None);
        Assert.Equal(StepState.Done, waiting.Setup.Step(StepKind.NvidiaBackup)!.State);
        nvidia.Profiles = EmptyNip; // a clean driver install left no customised profile
        return (context, nvidia, store, SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", skipped: false).Setup);
    }

    private string KeptFile(string runId, string name) => Path.Combine(VaultRoot, runId, name);

    private static SetupStep Restored(SetupContext context, PendingSetup ready) =>
        SetupWorkflowRunner.Run(ready, context, null, CancellationToken.None).Setup.Step(StepKind.NvidiaRestore)!;

    /// <summary>Every refusal: the step failed with its code, NVIDIA Profile Inspector imported nothing and was not even asked, and the driver's profiles are as the driver install left them.</summary>
    private static void RefusedBeforeTheTool(SetupStep restore, FakeNvidia nvidia, string code)
    {
        Assert.Equal(StepState.Failed, restore.State);
        Assert.Equal(code, restore.Value);
        Assert.Contains("nothing was changed", restore.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(nvidia.Imported);
        Assert.Empty(nvidia.Checks); // the import was never asked for: the refusal came first
        Assert.Equal(EmptyNip, nvidia.Profiles);
    }

    [Fact]
    public void A_backup_is_exported_by_the_administrator_route_and_kept_with_its_integrity_record_where_only_administrators_can_change_it()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Profiles = GameValuesNip;

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, [])), context, null, CancellationToken.None);

        Assert.Equal(1, nvidia.BackupExports); // never the user-token export
        var exported = File.ReadAllBytes(context.Store.RunFilePath(end.Setup.RunId, SetupWorkflowRunner.BackupFile)!);
        Assert.Equal(exported, File.ReadAllBytes(KeptFile(end.Setup.RunId, ProtectedNvidiaBackups.BackupName))); // the export's own bytes, nothing left out
        var record = File.ReadAllText(KeptFile(end.Setup.RunId, ProtectedNvidiaBackups.RecordName));
        Assert.Contains(ImportCheck.Of(exported).Sha256, record, StringComparison.Ordinal);
        Assert.Contains(end.Setup.RunId, record, StringComparison.Ordinal);
        Assert.Contains("kept where only administrators can change it", end.Setup.Step(StepKind.NvidiaBackup)!.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_verified_backup_is_put_back_whole_from_the_protected_copy_never_the_history_copy_with_every_game_profile_and_its_power_mode_and_low_latency()
    {
        var (context, nvidia, store, ready) = BackedUpAndDriverDone(GameValuesNip);
        var protectedCopy = KeptFile(ready.RunId, ProtectedNvidiaBackups.BackupName);

        var restore = Restored(context, ready);

        Assert.Equal(StepState.Done, restore.State);
        Assert.Equal(protectedCopy, Assert.Single(nvidia.Imported)); // the protected copy; the user-writable history copy is never handed to the tool
        Assert.Equal(ImportCheck.Of(File.ReadAllBytes(protectedCopy)), Assert.Single(nvidia.Checks));
        var profiles = NipFile.Parse(nvidia.Profiles);
        Assert.Equal(NipFile.Parse(GameValuesNip).Select(p => (p.Name, string.Join("|", p.Executables), string.Join("|", p.Settings))),
            profiles.Select(p => (p.Name, string.Join("|", p.Executables), string.Join("|", p.Settings)))); // every profile, program and value, unfiltered
        var game = Assert.Single(profiles, p => p.Name == "Some Game");
        Assert.Contains(game.Settings, s => s.Id == 0x1057EB71 && s.Value == "1");
        Assert.Contains(game.Settings, s => s.Id == 0x007BA09E && s.Value == "1");
    }

    [Fact]
    public void The_restores_check_reads_the_driver_through_the_trusted_route_so_a_forged_user_token_export_cannot_confirm_an_import_that_did_not_take()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        nvidia.ImportIgnored = true;              // the import exits 0 and changes nothing
        nvidia.UserTokenForgery = GameValuesNip;  // and a user's program has put a file that says everything is in place

        var restore = Restored(context, ready);

        Assert.Equal(StepState.Failed, restore.State);
        Assert.Contains("aren't in place after the import", restore.Detail, StringComparison.Ordinal);
        Assert.Equal(EmptyNip, nvidia.Profiles);
        Assert.Equal(2, nvidia.BackupExports); // the backup and the read-back, both through the administrator-only route
    }

    [Fact]
    public void The_restores_check_still_passes_when_the_import_took_whatever_a_user_token_export_says()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        nvidia.UserTokenForgery = EmptyNip; // a forged or stale file beside a per-user tool can't make a good restore look failed either

        var restore = Restored(context, ready);

        Assert.Equal(StepState.Done, restore.State);
    }

    [Fact]
    public void The_restore_after_a_restart_reads_the_backup_through_a_new_vault_and_still_puts_it_back()
    {
        var (context, nvidia, store, ready) = BackedUpAndDriverDone(GameValuesNip);
        var afterRestart = context with { NvidiaBackups = Vault() }; // a new process: nothing in memory, only what is on disk

        var restore = Restored(afterRestart, ready);

        Assert.Equal(StepState.Done, restore.State);
        Assert.Single(nvidia.Imported);
    }

    [Fact]
    public void A_replaced_backup_file_is_refused_before_the_tool_starts()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        var forged = NipWith("1").Replace("11306135", "274197361", StringComparison.Ordinal); // per-game power management someone wants imported
        File.WriteAllBytes(KeptFile(ready.RunId, ProtectedNvidiaBackups.BackupName), [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(forged)]);

        RefusedBeforeTheTool(Restored(context, ready), nvidia, SetupWorkflowRunner.RestoreNotVerified);
    }

    [Fact]
    public void A_changed_integrity_record_is_refused_before_the_tool_starts()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        var record = KeptFile(ready.RunId, ProtectedNvidiaBackups.RecordName);
        var text = File.ReadAllText(record);
        var sha = ImportCheck.Of(File.ReadAllBytes(KeptFile(ready.RunId, ProtectedNvidiaBackups.BackupName))).Sha256;
        File.WriteAllText(record, text.Replace(sha, new string('A', 64), StringComparison.Ordinal));

        var restore = Restored(context, ready);

        RefusedBeforeTheTool(restore, nvidia, SetupWorkflowRunner.RestoreNotVerified);
        Assert.Contains("SHA-256", restore.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"Schema":1}""")]
    [InlineData("""{"Schema":2,"RunId":"20261023T120000Z-setup","Length":10,"Sha256":"AA"}""")]
    [InlineData("""{"Schema":1,"RunId":"20991231T000000Z-setup","Length":10,"Sha256":"0000000000000000000000000000000000000000000000000000000000000000"}""")]
    [InlineData("not json")]
    [InlineData("")]
    public void A_record_that_is_malformed_for_another_run_or_of_another_schema_is_refused(string record)
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        File.WriteAllText(KeptFile(ready.RunId, ProtectedNvidiaBackups.RecordName), record);

        RefusedBeforeTheTool(Restored(context, ready), nvidia, SetupWorkflowRunner.RestoreNotVerified);
    }

    [Fact]
    public void A_missing_integrity_record_is_refused_before_the_tool_starts()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        File.Delete(KeptFile(ready.RunId, ProtectedNvidiaBackups.RecordName));

        var restore = Restored(context, ready);

        RefusedBeforeTheTool(restore, nvidia, SetupWorkflowRunner.RestoreNotVerified);
        Assert.Contains("integrity.json is missing", restore.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_backup_whose_size_changed_is_refused_before_the_tool_starts()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        File.AppendAllText(KeptFile(ready.RunId, ProtectedNvidiaBackups.BackupName), " ");

        var restore = Restored(context, ready);

        RefusedBeforeTheTool(restore, nvidia, SetupWorkflowRunner.RestoreNotVerified);
        Assert.Contains("bytes, and its record says", restore.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_backup_damaged_in_place_at_the_same_size_is_refused_before_the_tool_starts()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        var file = KeptFile(ready.RunId, ProtectedNvidiaBackups.BackupName);
        var bytes = File.ReadAllBytes(file);
        bytes[bytes.Length / 2] ^= 0x01;
        File.WriteAllBytes(file, bytes);

        RefusedBeforeTheTool(Restored(context, ready), nvidia, SetupWorkflowRunner.RestoreNotVerified);
    }

    [Fact]
    public void A_backup_where_programs_running_as_the_user_could_change_it_is_refused_even_when_its_file_and_record_agree()
    {
        var (context, nvidia, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        // A consistent forgery (file and record replaced together) is what the access list stops; here the place no longer passes its check, so nothing in it is believed.
        var unprotected = context with { NvidiaBackups = new ProtectedNvidiaBackups(() => true, () => VaultRoot, _ => "BUILTIN\\Users may write files here", _ => null) };

        RefusedBeforeTheTool(Restored(unprotected, ready), nvidia, SetupWorkflowRunner.RestoreNotVerified);

        var fileWritable = context with { NvidiaBackups = new ProtectedNvidiaBackups(() => true, () => VaultRoot, VaultTrust, _ => "it is owned by a user") };
        RefusedBeforeTheTool(Restored(fileWritable, ready), nvidia, SetupWorkflowRunner.RestoreNotVerified);
    }

    [Fact]
    public void A_backup_kept_only_in_the_history_folder_by_an_earlier_mesura_is_not_put_back_automatically_and_its_file_is_left_untouched()
    {
        var (context, nvidia, store, ready) = BackedUpAndDriverDone(GameValuesNip);
        Directory.Delete(Path.Combine(VaultRoot, ready.RunId), recursive: true); // what a setup started by an earlier Mesura has: the history copy only
        var legacy = store.RunFilePath(ready.RunId, SetupWorkflowRunner.BackupFile)!;
        var before = File.ReadAllBytes(legacy);

        var restore = Restored(context, ready);

        RefusedBeforeTheTool(restore, nvidia, SetupWorkflowRunner.RestoreLegacy);
        Assert.Contains(legacy, restore.Detail, StringComparison.Ordinal); // where the user finds it to import it themselves
        Assert.Equal(before, File.ReadAllBytes(legacy)); // neither deleted nor changed
        Assert.False(Directory.Exists(Path.Combine(VaultRoot, ready.RunId))); // and not moved into the protected place as if it were genuine
    }

    [Fact]
    public void Without_administrator_rights_the_backup_is_neither_kept_nor_put_back_and_nothing_falls_back_to_the_history_copy()
    {
        var (context, _, nvidia, _) = Pc();
        nvidia.Profiles = GameValuesNip;
        var notElevated = context with { NvidiaBackups = Vault(elevated: false) };

        var waiting = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), notElevated, null, CancellationToken.None);

        var backup = waiting.Setup.Step(StepKind.NvidiaBackup)!;
        Assert.Equal(StepState.Failed, backup.State);
        Assert.Equal(SetupWorkflowRunner.BackupNotProtected, backup.Value);
        Assert.Null(notElevated.Store.RunFilePath(waiting.Setup.RunId, SetupWorkflowRunner.BackupFile)); // no usable history copy either
        Assert.False(Directory.Exists(Path.Combine(VaultRoot, waiting.Setup.RunId)));
        Assert.Equal(StepState.Failed, waiting.Setup.Step(StepKind.NvidiaDriver)!.State); // the driver step never runs without a backup
        Assert.Empty(nvidia.Imported);

        // A backup kept by an elevated sitting is not put back by one that isn't.
        var (context2, nvidia2, _, ready) = BackedUpAndDriverDone(GameValuesNip);
        var restore = Restored(context2 with { NvidiaBackups = Vault(elevated: false) }, ready);
        Assert.Equal(StepState.Failed, restore.State);
        Assert.Equal(SetupWorkflowRunner.RestoreNotElevated, restore.Value);
        Assert.Empty(nvidia2.Checks);
    }

    [Fact]
    public void Without_a_protected_place_at_all_the_backup_fails_and_leaves_nothing_the_restore_could_use()
    {
        var (context, _, nvidia, _) = Pc();
        var none = context with { NvidiaBackups = null };

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, []), new SetupStep(StepKind.NvidiaDriver, []),
            new SetupStep(StepKind.NvidiaRestore, [])), none, null, CancellationToken.None);

        Assert.Equal(StepState.Failed, end.Setup.Step(StepKind.NvidiaBackup)!.State);
        Assert.Null(none.Store.RunFilePath(end.Setup.RunId, SetupWorkflowRunner.BackupFile));
        Assert.Empty(nvidia.Imported);
    }

    [Fact]
    public void A_backup_step_that_fails_after_keeping_the_protected_copy_removes_it_so_no_restorable_backup_is_left()
    {
        var (context, _, nvidia, store) = Pc();
        nvidia.Profiles = GameValuesNip;
        // The history copy can't be written: its folder's place is taken by a file.
        var runId = "20261023T120000Z-setup";
        Directory.CreateDirectory(Path.Combine(_dir, "store", "history"));
        File.WriteAllText(Path.Combine(_dir, "store", "history", runId), "in the way");

        var end = SetupWorkflowRunner.Run(Plan(new SetupStep(StepKind.NvidiaBackup, [])), context, null, CancellationToken.None);

        Assert.Equal(StepState.Failed, end.Setup.Step(StepKind.NvidiaBackup)!.State);
        Assert.False(Directory.Exists(Path.Combine(VaultRoot, runId)));
        Assert.Equal(BackupRefusal.Missing, Vault().Open(runId).Refusal);
    }

    [Fact]
    public void The_built_in_profile_import_names_the_bytes_mesura_rendered_so_a_file_changed_in_the_history_folder_is_not_imported()
    {
        var (context, _, nvidia, _) = Pc(battery: false);
        var plan = NvidiaPlan("20261024T120000Z-setup");
        var waiting = SetupWorkflowRunner.Run(plan, context, null, CancellationToken.None);
        var done = SetupWorkflowRunner.FinishDriver(waiting.Setup, context, "621.01", skipped: true);

        var end = SetupWorkflowRunner.Run(done.Setup, context, null, CancellationToken.None).Setup;

        Assert.Equal(StepState.Done, end.Step(StepKind.NvidiaProfile)!.State);
        Assert.Equal(ImportCheck.Of(NvidiaProfiles.Designated.Bytes()), nvidia.Checks[^1]); // the check is Mesura's own bytes, not whatever the kept file holds
    }
}
