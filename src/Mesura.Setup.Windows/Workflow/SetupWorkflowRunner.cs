using Mesura.Core.Apps;
using Mesura.Core.Config;
using Mesura.Core.Nvidia;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Config;
using Mesura.Setup.Windows.Nvidia;

namespace Mesura.Setup.Windows.Workflow;

/// <summary>What a setup works with: the operations it composes, the stores, and where config files are.</summary>
/// <param name="ConfigBundle">The bundle the apps step sets newly installed apps up from (Mesura's defaults or the user's saved configuration), or <c>null</c> for none.</param>
/// <param name="RefreshReader">Re-reads the system before the Windows step (its before-images come from the system as it is then).</param>
/// <param name="Locate">Where each app's config files are (tests pass temporary files); the real locations by default.</param>
/// <param name="IsRunning">Whether an app's process runs (tests decide); the real check by default.</param>
/// <param name="ReadBattery">
/// Whether this PC has a system battery now (<c>null</c> when that can't be read), for fitting the NVIDIA profile to it;
/// without it the battery counts as unread.
/// </param>
public sealed record SetupContext(
    AppInstallService Installer,
    AppCatalog Apps,
    WindowsCatalog WindowsCatalog,
    WindowsConfigurator? Windows,
    SetupStore Store,
    INvidiaTools Nvidia,
    Func<DateTimeOffset> Clock,
    ConfigBundleFile? ConfigBundle,
    Action? RefreshReader = null,
    Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? Locate = null,
    Func<string, bool>? IsRunning = null,
    Func<bool?>? ReadBattery = null,
    IRestorePoints? RestorePoints = null,
    Func<NvInstallChecklist, bool>? ConfirmDriverInstall = null,
    INvidiaBackupVault? NvidiaBackups = null)
{
    /// <summary>The journal of the step being run (set by the runner for each step): its app settings and Windows changes are on the disk before they are made, until the record holds them.</summary>
    internal RunJournalFile? Journal { get; init; }
}

/// <summary>One sitting of a setup: where it stands now, its history record so far, and anything to tell the user.</summary>
/// <param name="KeptSettings">Apps this sitting installed that already had settings on this PC, which were left as they were.</param>
/// <param name="RecordError">Why the history record couldn't be written, if it couldn't.</param>
/// <param name="SaveError">
/// Why the setup's progress, or what an earlier sitting changed, couldn't be saved, if it couldn't: the sitting stopped there, so nothing ran unrecorded.
/// </param>
public sealed record SetupSitting(PendingSetup Setup, SetupRun Run, IReadOnlyList<string> KeptSettings, string? RecordError, string? SaveError = null);

/// <summary>
/// Runs a setup (D031, D032): the steps the user confirmed, in order — runtimes, apps and their set-up, Windows settings,
/// NVIDIA profile backup, NVIDIA driver, NVIDIA profile restore, NVIDIA profile import — with the existing operations (the winget installer,
/// <see cref="ConfigService"/>, <see cref="WindowsConfigurator"/>) and the NVIDIA tools. After every step the progress is
/// written to the setup store, so a restart or a closed window loses nothing and repeats nothing. It stops at the NVIDIA
/// driver step, which the user carries out in NVCleanstall; <see cref="FinishDriver"/> records how that ended and the
/// next sitting carries on. Every sitting adds to one history record.
/// </summary>
public static class SetupWorkflowRunner
{
    /// <summary>The name of the NVIDIA profile backup in the run's folder.</summary>
    public const string BackupFile = "nvidia-profiles-before.nip";

    /// <summary>The backup step's value when no backup could be kept where only administrators can change it (2026-12-12): the step failed and nothing is put back.</summary>
    public const string BackupNotProtected = "backup-not-protected";

    /// <summary>The restore step's value when the kept backup didn't verify (changed, its record missing or wrong, or its place not protected): NVIDIA Profile Inspector was not started.</summary>
    public const string RestoreNotVerified = "restore-not-verified";

    /// <summary>The restore step's value when the backup was made by an earlier Mesura and has no integrity record kept where only administrators can change it: not put back automatically.</summary>
    public const string RestoreLegacy = "restore-legacy";

    /// <summary>The restore step's value when Mesura isn't running as administrator, so the backup is neither checked nor imported.</summary>
    public const string RestoreNotElevated = "restore-not-elevated";

    /// <summary>
    /// Runs every pending step until the setup is finished, a step waits on the user, or <paramref name="cancellationToken"/>
    /// fires (the step it stopped in stays pending, to run again).
    /// </summary>
    /// <param name="operation">The history record's operation: <c>setup</c>, or <c>apps-install</c> for an install from Apps.</param>
    /// <param name="persist">
    /// Whether progress is kept as the unfinished setup. An install from Apps is one step that never waits, so it isn't,
    /// and it leaves an unfinished setup from Optimize as it was.
    /// </param>
    public static SetupSitting Run(PendingSetup setup, SetupContext context, Action<StepKind, string>? onProgress, CancellationToken cancellationToken,
        string operation = "setup", bool persist = true)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(context);
        var installs = new List<InstallOutcome>();
        var config = new List<ConfigImportOutcome>();
        var windows = new List<WindowsOpOutcome>();
        var steps = new List<SetupStepOutcome>();
        var kept = new List<string>();
        var adjusted = new List<ProfileAdjustment>();

        string? recordError = null;
        string? saveError = null;
        SetupRun Sitting() => SetupRun.Create(setup.RunId, operation, null, setup.StartedUtc, SetupRun.Stamp(context.Clock()), installs, config, windows, steps);

        // What an earlier sitting of this setup changed and only its journal holds (it died and wasn't recovered yet, or its record couldn't be written) is recorded before anything else: this
        // sitting's record removes the journal. When that can't be done nothing runs, so the original values are never given up for the sake of going on.
        if (KeepEarlier(setup, context) is { } notKept)
        {
            return new SetupSitting(setup, Sitting(), kept, null, notKept);
        }

        context = context with { Clock = RunClock.After(context.Store, setup.RunId, context.Clock) };

        // Kept before the first step too, so a setup interrupted in its first step (cancelled, or Mesura closed) continues.
        if (persist && !setup.Finished && (saveError = KeepUnreadable(context) ?? TrySave(setup, context.Store)) is not null)
        {
            return new SetupSitting(setup, Sitting(), kept, null, saveError);
        }

        // A step of the first kinds (runtimes, apps, Windows) is recorded as a step only when an earlier sitting marked it unfinished; its outcome then replaces that mark.
        var marked = MarkedUnfinished(setup, context.Store);
        while (setup.Next is { State: StepState.Pending } step && !cancellationToken.IsCancellationRequested)
        {
            onProgress?.Invoke(step.Kind, "");
            context = context with { Journal = new RunJournalFile(context.Store, setup.RunId, operation, context.Clock()) };
            StepState state;
            string detail;
            string? value;
            try
            {
                (state, detail, value) = step.Kind switch
                {
                    StepKind.Runtimes => Runtimes(step, context, installs, onProgress, cancellationToken),
                    StepKind.Apps => Apps(step, setup.RunId, context, installs, config, kept, onProgress, cancellationToken),
                    StepKind.Windows => Windows(step, setup.RunId, context, windows, cancellationToken),
                    StepKind.NvidiaBackup => Backup(setup.RunId, context, installs, onProgress, cancellationToken),
                    StepKind.NvidiaDriver => Driver(setup, context, installs, onProgress, cancellationToken),
                    StepKind.NvidiaRestore => Restore(setup, context, cancellationToken),
                    _ => ImportProfile(setup, context, adjusted, cancellationToken),
                };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
            {
                // One step's failure is recorded and the next steps still run, as a failed app install doesn't stop a batch.
                (state, detail, value) = (StepState.Failed, e.Message, null);
                if (KeepEarlier(setup, context) is { } lost)
                {
                    // It had changed something before it stopped, and that can't be recorded now: the journal stays, and nothing that would remove it runs.
                    return new SetupSitting(setup, Sitting(), kept, recordError, lost);
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break; // stopped part-way: the step runs again when the setup continues (what it finished is skipped then); marked in the record below
            }

            setup = setup.With(step.Kind, state, detail, value);
            if (step.Kind >= StepKind.NvidiaBackup || marked.Contains(step.Kind))
            {
                steps.Add(new SetupStepOutcome(step.Kind, state, detail, value,
                    step.Kind == StepKind.NvidiaProfile && adjusted.Count > 0 ? [.. adjusted] : null));
            }

            // Recorded after every step, then the progress saved: a crash or a power cut later in the sitting loses
            // neither what this step did nor the fact that it is done.
            recordError = Record(setup, Sitting(), context.Store) ?? recordError;
            if (persist && (saveError = TrySave(setup, context.Store)) is not null)
            {
                break;
            }
        }

        // Product quality, Phase 1 (D-5): a sitting the user cancelled, part-way through a step or between two, marks the step it stopped at in the record, so
        // neither Activity nor the Setup page reads the sitting as finished; what the steps already did is in the record as itself. The mark is replaced by the
        // step's outcome when the setup continues, or becomes "stopped by you" when it is discarded.
        if (cancellationToken.IsCancellationRequested && setup.Next is { State: StepState.Pending } stoppedAt && steps.All(s => s.Kind != stoppedAt.Kind))
        {
            steps.Add(new SetupStepOutcome(stoppedAt.Kind, StepState.Pending, "Stopped part-way; continue the setup to finish this step."));
        }

        var run = Sitting();
        return new SetupSitting(setup, run, kept, Record(setup, run, context.Store) ?? recordError, saveError);
    }

    /// <summary>
    /// Records how the NVIDIA driver step ended: done when the installed driver changed (or the user says it is done),
    /// skipped when the user chose to skip it. The setup is saved; the next <see cref="Run"/> carries on.
    /// </summary>
    /// <param name="installedNow">The driver as NVIDIA numbers it now, if it could be read.</param>
    public static SetupSitting FinishDriver(PendingSetup setup, SetupContext context, string? installedNow, bool skipped)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(context);
        var atStart = setup.Nvidia?.DriverAtStart ?? "";
        var (state, detail) = skipped
            ? (StepState.Skipped, "Skipped by the user; the driver wasn't changed by this setup.")
            : installedNow is { Length: > 0 } now && now != atStart
                ? (StepState.Done, $"Driver {Describe(atStart)} -> {now}.")
                : (StepState.Done, $"Marked done by the user; the driver reads {Describe(installedNow ?? atStart)}.");
        setup = setup.With(StepKind.NvidiaDriver, state, detail, installedNow);
        var run = SetupRun.Create(setup.RunId, "setup", null, setup.StartedUtc, SetupRun.Stamp(context.Clock()), [], [], [],
            [new SetupStepOutcome(StepKind.NvidiaDriver, state, detail, installedNow)]);
        var recordError = Record(setup, run, context.Store, keepJournal: true); // it holds nothing of a sitting that may have died before this
        return new SetupSitting(setup, run, [], recordError, TrySave(setup, context.Store));
    }

    /// <summary>
    /// Stops a setup: its unfinished steps are left undone and the record keeps what was done. Product quality, Phase 1 (D-5): every step not done (waiting,
    /// stopped part-way, or never started) is recorded as <see cref="StepState.Stopped"/>, so the run reads "Stopped by you" with those steps named, never
    /// "Done", and Activity doesn't keep asking to continue a setup that is gone. A setup that changed nothing yet has no record and gets none.
    /// </summary>
    public static void Discard(SetupStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (Pending(store) is { } setup && store.ReadRunRecord(setup.RunId) is { } json)
        {
            try
            {
                var run = SetupRun.FromJson(json);
                const string Why = "Not done: the setup was discarded before this step finished.";
                var recorded = run.SetupSteps.Select(s => s.State is StepState.Waiting or StepState.Pending ? s with { State = StepState.Stopped, Detail = Why } : s).ToList();
                var notStarted = setup.Steps
                    .Where(s => !s.Finished && recorded.All(r => r.Kind != s.Kind))
                    .Select(s => new SetupStepOutcome(s.Kind, StepState.Stopped, Why));
                recorded.AddRange(notStarted);
                if (recorded.Any(s => s.State == StepState.Stopped))
                {
                    store.WriteRunRecord(setup.RunId, (run with { Steps = recorded }).ToJson(), keepJournal: true);
                }
            }
            catch (FormatException)
            {
                // An unreadable record is left as it is.
            }
        }

        store.ClearPendingSetup();
    }

    /// <summary>The unfinished setup in the store, or <c>null</c> (none, or a file this build can't read).</summary>
    public static PendingSetup? Pending(SetupStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            return store.ReadPendingSetup() is { } json ? PendingSetup.FromJson(json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// An unfinished setup this build can't read (a newer Mesura's, a damaged file) was never offered to be continued, and the setup that starts now would take its place: it is kept beside it. An
    /// error to show when it can't be, or <c>null</c>.
    /// </summary>
    private static string? KeepUnreadable(SetupContext context)
    {
        try
        {
            if (context.Store.ReadPendingSetup() is { } json)
            {
                _ = PendingSetup.FromJson(json);
            }

            return null;
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            try
            {
                context.Store.KeepUnreadablePendingSetup(context.Clock());
                return null;
            }
            catch (Exception kept) when (kept is IOException or UnauthorizedAccessException)
            {
                return kept.Message;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>Records what only the journal of this setup still holds (<see cref="RunRecovery.BeforeContinuing"/>); why that couldn't be done, or <c>null</c>.</summary>
    private static string? KeepEarlier(PendingSetup setup, SetupContext context)
    {
        if (!context.Store.HasJournal(setup.RunId))
        {
            return null;
        }

        context.RefreshReader?.Invoke();
        return RunRecovery.BeforeContinuing(context.Store, setup.RunId, c => context.Windows?.Check(c) ?? ChangeState.Other, context.Clock, context.Locate);
    }

    private static string Describe(string version) => version.Length > 0 ? version : "unknown";

    /// <summary>Saves the setup's progress (or removes it once finished); an error to show, or <c>null</c>.</summary>
    private static string? TrySave(PendingSetup setup, SetupStore store)
    {
        try
        {
            if (setup.Finished)
            {
                store.ClearPendingSetup();
            }
            else
            {
                store.WritePendingSetup(setup.ToJson());
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>Adds this sitting to the setup's history record (one record per setup); an error to show, or <c>null</c>.</summary>
    private static string? Record(PendingSetup setup, SetupRun sitting, SetupStore store, bool keepJournal = false)
    {
        try
        {
            SetupRun? earlier = null;
            if (store.ReadRunRecord(setup.RunId) is { } json)
            {
                earlier = SetupRun.FromJson(json);
            }

            var run = earlier is null ? sitting : earlier.Then(sitting);
            // Nothing done or waiting yet (a cancel mark alone is not something done): no record, as a profile re-run that finds everything done leaves none.
            if (earlier is null && (run with { Steps = [.. run.SetupSteps.Where(s => s.State != StepState.Pending)] }).ChangedNothing)
            {
                return null;
            }

            store.WriteRunRecord(setup.RunId, run.ToJson(), keepJournal);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return e.Message;
        }
    }

    private static (StepState, string, string?) Runtimes(SetupStep step, SetupContext context, List<InstallOutcome> installs,
        Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        var packages = step.Items.Select(VcRuntimes.ById).OfType<VcRuntime>().Select(r => r.Package).ToList();

        // A runtime whose state can't be read now (the registry wasn't readable) is never installed blind: it may be there.
        var plan = context.Installer.BuildPlan(packages);
        var unknown = plan.Where(p => p.State == InstallState.Unknown)
            .Select(p => new InstallOutcome(p.Package.Id, p.Package.WingetId, InstallStatus.Failed, "Whether it is installed couldn't be read, so it wasn't installed."));
        var outcomes = context.Installer.Install([.. plan.Where(p => p.State != InstallState.Unknown)], skipInstalled: true,
            (package, line) => onProgress?.Invoke(StepKind.Runtimes, $"{package.Name}: {line.Trim()}"), cancellationToken).Concat(unknown).ToList();
        installs.AddRange(outcomes);
        return Summarise(outcomes, "runtime");
    }

    private static (StepState, string, string?) Apps(SetupStep step, string runId, SetupContext context, List<InstallOutcome> installs,
        List<ConfigImportOutcome> config, List<string> kept, Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        var packages = step.Items.Select(context.Apps.ById).OfType<AppPackage>().ToList();
        var bundle = context.ConfigBundle;
        var ports = bundle is null
            ? []
            : packages.Select(p => ConfigCatalog.ById(p.Id)).OfType<ConfigPortDefinition>().Where(p => bundle.Apps.ContainsKey(p.Id)).ToList();

        // Settings already on this PC (left by an earlier install, or kept by an uninstaller) are the user's: the set-up
        // after an install never overwrites them; they change only from Configurations, with a preview.
        var locate = context.Locate ?? ConfigLocator.Locate;
        var hadSettings = ports.Where(p => locate(p).Any(f => f.Exists)).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outcomes = Install(context, packages, StepKind.Apps, onProgress, cancellationToken);
        installs.AddRange(outcomes);

        // Then set up the apps this run installed that had no settings yet; an app found already installed isn't set up.
        var ready = outcomes.Where(o => o.Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired)
            .Select(o => o.AppId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var configure = ports.Where(p => ready.Contains(p.Id) && !hadSettings.Contains(p.Id)).ToList();
        kept.AddRange(ports.Where(p => ready.Contains(p.Id) && hadSettings.Contains(p.Id)).Select(p => p.Id));

        // Set up even when the rest was cancelled: an app this run installed gets the set-up the user confirmed now, since a
        // later sitting finds it already installed and wouldn't set it up.
        if (bundle is not null && configure.Count > 0)
        {
            config.AddRange(ConfigService.Import(bundle, configure, context.Store, runId, context.Locate, context.IsRunning, context.Journal));
        }

        var (state, detail, value) = Summarise(outcomes, "app");
        return config.Any(c => c.Status == ConfigImportStatus.Failed || c.NotConfirmed) && state == StepState.Done
            ? (StepState.Partial, detail + (config.Any(c => c.Status == ConfigImportStatus.Failed) ? " Some app settings couldn't be set up." : " Some app settings aren't confirmed."), value)
            : (state, detail, value);
    }

    private static (StepState, string, string?) Windows(SetupStep step, string runId, SetupContext context, List<WindowsOpOutcome> windows, CancellationToken cancellationToken)
    {
        if (context.Windows is null)
        {
            return (StepState.Failed, "Windows settings can't be changed from here.", null);
        }

        var ops = step.Items.Select(context.WindowsCatalog.ById).OfType<WindowsOperation>().ToList();
        context.RefreshReader?.Invoke();
        // The setup's journal: each change is on disk before it is made, and the setup's record, written after this step, replaces it (0.8).
        var outcomes = context.Windows.Apply(ops, cancellationToken, context.Journal ?? new RunJournalFile(context.Store, runId, "setup", context.Clock()));
        // Dated here, once: the sitting is recorded after every step and again at its end, and the same change with two times would be kept as two changes (SetupRun.Then).
        var written = SetupRun.Stamp(context.Clock());
        windows.AddRange(outcomes.Select(o => o.Changes.Count == 0 ? o : o with { Changes = [.. o.Changes.Select(c => c with { WrittenUtc = written })] }));
        var applied = outcomes.Count(o => o.Status == WindowsOpStatus.Applied);
        var fine = outcomes.Count(o => o.Ok);
        return fine == outcomes.Count
            ? (StepState.Done, $"{applied} of {outcomes.Count} Windows setting(s) applied.", null)
            : (fine > 0 ? StepState.Partial : StepState.Failed, $"{applied} of {outcomes.Count} applied; {outcomes.Count - fine} didn't.", null);
    }

    /// <summary>The backup step's value when its export was read and held no customised profile.</summary>
    internal const string NothingToBackUp = "nothing-to-back-up";

    private static (StepState, string, string?) Backup(string runId, SetupContext context, List<InstallOutcome> installs,
        Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        if (Inspector(context, installs, onProgress, cancellationToken) is not { } inspector)
        {
            return (StepState.Failed, "NVIDIA Profile Inspector couldn't be installed or found, so the NVIDIA profiles weren't backed up.", null);
        }

        if (!inspector.CanMerge)
        {
            // An old copy is brought up to date by the setup itself (winget upgrade), as a missing one is installed; only when that doesn't work does the user hear about it.
            inspector = UpgradeInspector(context, inspector, onProgress, cancellationToken);
        }

        if (!inspector.CanMerge)
        {
            return (StepState.Failed, $"NVIDIA Profile Inspector {inspector.Version} is too old to put a backup back without replacing profiles, and Mesura couldn't update it. "
                + "Update it (winget upgrade --id Orbmu2k.nvidiaProfileInspector), then run the setup again.", null);
        }

        onProgress?.Invoke(StepKind.NvidiaBackup, "Exporting your NVIDIA profiles");
        // 2026-12-12: the backup is exported only by NVIDIA Profile Inspector running as administrator from a protected folder (never the user-token route), and kept where only
        // administrators can change it; it is what the restore imports with administrator rights.
        var export = context.Nvidia.ExportTrusted(inspector, cancellationToken);
        if (export.Content is null)
        {
            return (StepState.Failed, export.Error ?? "The NVIDIA profiles couldn't be exported.", null);
        }

        IReadOnlyList<NipProfile> profiles;
        try
        {
            profiles = NipFile.Parse(NipFile.Decode(export.Content));
        }
        catch (FormatException e)
        {
            return (StepState.Failed, e.Message, null);
        }

        if (NipFile.SettingCount(profiles) == 0)
        {
            // A real, read result: the export parsed and holds no customised setting. The value says so, so the install gate can tell it from a step that was merely not run.
            return (StepState.Skipped, "No customised NVIDIA profiles: nothing to back up.", NothingToBackUp);
        }

        // The copy the restore uses: kept, with its integrity record, where only administrators can change it. Nothing falls back to the history folder when that isn't possible.
        if (context.NvidiaBackups is not { } vault)
        {
            return (StepState.Failed, "No place only administrators can change is available for the NVIDIA profile backup, so none was kept and the driver step won't run.", BackupNotProtected);
        }

        var (protectedCheck, refusal) = vault.Keep(runId, export.Content);
        if (protectedCheck is null)
        {
            return (StepState.Failed, refusal ?? "The NVIDIA profile backup couldn't be kept where only administrators can change it.", BackupNotProtected);
        }

        // "Backed up" is said only about a file that is there and reads back as the export: written, read again, compared byte for byte, and parsed to the same settings. This copy, in the
        // run's history folder, is the user's own to read or import by hand; it is never what the restore imports.
        string kept;
        try
        {
            kept = context.Store.KeepRunFile(runId, BackupFile, export.Content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            vault.Discard(runId);
            throw;
        }

        byte[] written;
        try
        {
            written = File.ReadAllBytes(kept);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            vault.Discard(runId);
            return (StepState.Failed, $"The backup was written to {kept} but couldn't be read back: {e.Message}", null);
        }

        if (!written.AsSpan().SequenceEqual(export.Content))
        {
            vault.Discard(runId);
            return (StepState.Failed, $"The backup file {kept} doesn't hold what NVIDIA Profile Inspector exported (it is {written.Length} bytes, the export {export.Content.Length}), so it is not used.", null);
        }

        return (StepState.Done, $"Backed up {NipFile.SettingCount(profiles)} setting(s) in {profiles.Count} profile(s)"
            + (export.Route is null ? "" : $" (NVIDIA Profile Inspector ran {export.Route})")
            + $"; kept where only administrators can change it, SHA-256 {protectedCheck.Sha256[..16]}….", BackupFile);
    }

    private static (StepState, string, string?) Driver(PendingSetup setup, SetupContext context, List<InstallOutcome> installs,
        Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        // The plan was "back up, then the driver": without the backup a driver install (a clean one above all) could reset
        // the user's profiles with no copy left, so NVCleanstall isn't opened.
        if (setup.Step(StepKind.NvidiaBackup) is { State: StepState.Failed })
        {
            return (StepState.Failed, "The NVIDIA profile backup failed, so NVCleanstall wasn't opened: a driver install could reset your profiles "
                + "with no copy left. Fix what the backup step says and run the setup again, or install the driver yourself.", null);
        }

        // Product quality, D-3 (2026-12-17): NVCleanstall is installed through winget only while its catalog entry is a winget one. Today it is a manual entry
        // (winget's package points at a download TechPowerUp no longer serves), so nothing is installed and the step says where the user gets it.
        var path = context.Nvidia.FindNvCleanstall();
        var package = context.Apps.ById("nvcleanstall");
        if (path is null && package is { Source: not AppSource.Manual })
        {
            var outcomes = Install(context, [package], StepKind.NvidiaDriver, onProgress, cancellationToken);
            installs.AddRange(outcomes);
            path = context.Nvidia.FindNvCleanstall();
        }

        if (path is null)
        {
            return (StepState.Failed, package is { Source: AppSource.Manual, Url.Length: > 0 }
                ? $"NVCleanstall isn't installed, so the driver step didn't start and the driver wasn't changed. Mesura doesn't install NVCleanstall: winget's package for it "
                    + $"points at a download that no longer works. Get it from TechPowerUp, its maker ({package.Url}), install it, then run the setup again; or install the driver yourself."
                : "NVCleanstall couldn't be installed or found, so the driver step didn't start and the driver wasn't changed.", null);
        }

        // The automated route first (the owner's choice): Mesura sets NVCleanstall up through its window and presses Install. Whatever stops it leaves NVCleanstall open and the
        // step waiting, exactly as the guided route does, with the reason in the detail; and when it cannot be attempted at all, the guided route starts as before.
        var automated = setup.Nvidia is { } target
            ? context.Nvidia.AutomateDriver(target, path, Preflight(setup, context), context.ConfirmDriverInstall ?? (_ => false), message => onProgress?.Invoke(StepKind.NvidiaDriver, message), cancellationToken)
            : new NvAutomationOutcome(false, false, "");
        if (automated.Attempted)
        {
            var was = Describe(setup.Nvidia?.DriverAtStart ?? "");
            return automated.InstallStarted
                ? (StepState.Waiting, $"{automated.Detail} The driver was {was}; the setup continues when it changes.", null)
                : (StepState.Waiting, $"NVCleanstall is open but the automatic setup stopped: {automated.Detail} Finish it in NVCleanstall; the driver was {was}.", null);
        }

        return context.Nvidia.LaunchNvCleanstall(path) is { } error
            ? (StepState.Failed, error, null)
            : (StepState.Waiting, $"NVCleanstall started{(automated.Detail.Length > 0 ? $" for you to set up ({automated.Detail})" : "")}; the driver was {Describe(setup.Nvidia?.DriverAtStart ?? "")}.", null);
    }

    /// <summary>
    /// What must be true before the automated route may press Install, first part (the owner's order): a restore point, made now (Windows makes one automatic point per 24 hours and skips another:
    /// then a point from the last 24 hours counts, and is named), and the NVIDIA profile backup this setup made.
    /// </summary>
    private static NvPreflight Preflight(PendingSetup setup, SetupContext context)
    {
        string point;
        var pointOk = false;
        if (context.RestorePoints is not { } restore)
        {
            point = "none was asked for (this setup has no restore point support)";
        }
        else
        {
            var made = restore.TryCreate("Mesura: before the NVIDIA driver install");
            var recent = restore.List().FirstOrDefault(p => context.Clock() - p.Created < TimeSpan.FromHours(24));
            if (made.Made)
            {
                point = "made just now";
                pointOk = true;
            }
            else if (made.Failure == RestoreFailure.Skipped && recent is not null)
            {
                point = $"Windows made none now (one per 24 hours); the one from {recent.Created.LocalDateTime:g} ('{recent.Description}') stands";
                pointOk = true;
            }
            else
            {
                point = made.Sentence ?? "Windows made none";
            }
        }

        // In place means a backup that was made and read back, or an export that was read and holds nothing customised (nothing to lose). A step that failed or never ran is not.
        var backup = setup.Step(StepKind.NvidiaBackup);
        var backupOk = backup is { State: StepState.Done } or { State: StepState.Skipped, Value: NothingToBackUp };
        var backupText = backup is null ? "this setup has no backup step" : backupOk ? $"{(backup.State == StepState.Done ? "done" : "nothing to back up")} ({backup.Detail})" : $"{backup.State}: {backup.Detail}";
        return new NvPreflight(point, pointOk, backupText, backupOk);
    }

    private static (StepState, string, string?) Restore(PendingSetup setup, SetupContext context, CancellationToken cancellationToken)
    {
        if (setup.Step(StepKind.NvidiaBackup) is { State: StepState.Failed })
        {
            return (StepState.Skipped, "The backup failed and the driver step didn't run: nothing to put back.", null);
        }

        if (setup.Step(StepKind.NvidiaBackup)?.Value is not { } name || name == NothingToBackUp)
        {
            return (StepState.Skipped, "No customised NVIDIA profiles were backed up: nothing to put back.", null);
        }

        // 2026-12-12: only the backup kept where only administrators can change it is put back, and only when it is the file its integrity record names. The copy in the run's history
        // folder is never imported: programs running as the user can change it. Every refusal comes before NVIDIA Profile Inspector is started, so the driver is not touched.
        if (context.NvidiaBackups is not { } vault)
        {
            return (StepState.Failed, "No place only administrators can change is available to check the NVIDIA profile backup, so it wasn't put back. Nothing was changed.", RestoreNotVerified);
        }

        var opening = vault.Open(setup.RunId);
        if (opening.Backup is not { } verified)
        {
            if (opening.Refusal == BackupRefusal.NotElevated)
            {
                return (StepState.Failed, opening.Reason ?? "Mesura isn't running as administrator.", RestoreNotElevated);
            }

            if (opening.Refusal == BackupRefusal.Missing && context.Store.RunFilePath(setup.RunId, name) is { } legacy)
            {
                // A backup an earlier Mesura kept only in the history folder: nothing vouches for it, so it is not imported with administrator rights. Left where it is, unchanged.
                return (StepState.Failed, "This setup's NVIDIA profile backup was made by an earlier Mesura and has no integrity record kept where only administrators can change it, so Mesura "
                    + $"doesn't put it back with administrator rights. Nothing was changed. The file is still at {legacy}; to put it back yourself, open it in NVIDIA Profile Inspector, "
                    + "check that it holds the profiles you expect, and import it there (docs/nvidia-profile.md, Undoing it).", RestoreLegacy);
            }

            return (StepState.Failed, (opening.Reason ?? "The NVIDIA profile backup couldn't be checked.") + " It wasn't put back, and nothing was changed.", RestoreNotVerified);
        }

        if (context.Nvidia.FindProfileInspector() is not { } inspector)
        {
            return (StepState.Failed, "NVIDIA Profile Inspector isn't there any more, so the profiles weren't put back.", null);
        }

        var backup = NipFile.Parse(NipFile.Decode(verified.Content));
        if (context.Nvidia.MergeImport(inspector, verified.Path, verified.Check, cancellationToken) is { } error)
        {
            return (StepState.Failed, error, null);
        }

        // Verified, not assumed: NVIDIA Profile Inspector exits with 0 whether or not the import worked.
        var readback = context.Nvidia.ExportTrusted(inspector, cancellationToken); // 2026-12-12: the check reads the driver through the administrator-only route, never the user-token export, so a file a user's program wrote can't confirm an import that didn't take
        if (readback.Content is null)
        {
            return (StepState.Failed, "The profiles were imported, but couldn't be read back to check them: " + readback.Error, null);
        }

        var missing = NipFile.Missing(backup, NipFile.Parse(NipFile.Decode(readback.Content)));
        return missing.Count == 0
            ? (StepState.Done, $"Put back and checked {NipFile.SettingCount(backup)} setting(s).", null)
            : (StepState.Failed, $"{missing.Count} setting(s) aren't in place after the import: {string.Join(", ", missing.Take(5))}.", null);
    }

    /// <summary>
    /// Imports the NVIDIA profile the configuration names (D032), after the driver step — a driver installed, or none
    /// needed — and the restore of the user's own profiles: Mesura's own file, checked against its SHA-256 and kept
    /// unchanged in the run's folder; a copy fitted to this PC when it has a battery or it can't be told
    /// (<see cref="NvidiaProfilePortability"/>), kept beside it; that is merged in (other profiles and settings stay),
    /// then read back and compared setting by setting, because NVIDIA Profile Inspector exits with 0 whether or not an
    /// import worked. It never runs without the backup taken first, and a missing profile is a failure to fix, not a
    /// silent skip.
    /// </summary>
    /// <param name="adjusted">Receives the settings changed to fit this PC, for the record.</param>
    private static (StepState, string, string?) ImportProfile(PendingSetup setup, SetupContext context, List<ProfileAdjustment> adjusted,
        CancellationToken cancellationToken)
    {
        adjusted.Clear();
        if (setup.Step(StepKind.NvidiaBackup) is { State: StepState.Failed })
        {
            return (StepState.Failed, "The NVIDIA profile backup failed, so no profile was imported over your profiles. "
                + "Fix what the backup step says and run the setup again.", null);
        }

        if (setup.Nvidia?.Profile is not { } reference)
        {
            return (StepState.Failed, "The NVIDIA configuration names no NVIDIA profile, so none was imported. "
                + "Choose one in Setup's NVIDIA card, then run the setup again.", null);
        }

        var (bytes, error) = NvidiaProfiles.Load(reference);
        if (bytes is null || NvidiaProfiles.ById(reference.Id) is not { } profile)
        {
            return (StepState.Failed, error ?? $"The NVIDIA profile '{reference.Id}' couldn't be read.", null);
        }

        if (context.Nvidia.FindProfileInspector() is not { } inspector)
        {
            return (StepState.Failed, "NVIDIA Profile Inspector isn't there any more, so the NVIDIA profile wasn't imported.", null);
        }

        // Fitted to the kind of PC (a battery or none) read now.
        var portable = NvidiaProfilePortability.Adapt(bytes, context.ReadBattery?.Invoke());
        var original = context.Store.KeepRunFile(setup.RunId, profile.FileName, bytes);
        var path = portable.Adjusted ? context.Store.KeepRunFile(setup.RunId, profile.AdjustedFileName, portable.Content) : original;
        adjusted.AddRange(portable.Adjustments);
        var file = portable.Adjusted
            ? $"{profile.Name}, fitted to this PC ({profile.AdjustedFileName}, SHA-256 "
                + $"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(portable.Content))[..16]}…; the original {profile.FileName} is kept unchanged beside it). "
                + string.Join(" ", portable.Adjustments.Select(a => $"{a.Setting}: {a.OriginalShort} -> {a.Imported ?? "left out"}. {a.Reason}"))
            : $"{profile.Name}, unchanged ({profile.FileName}).";
        if (context.Nvidia.MergeImport(inspector, path, ImportCheck.Of(portable.Adjusted ? portable.Content : bytes), cancellationToken) is { } importError)
        {
            return (StepState.Failed, $"{importError} File: {file}", null);
        }

        var readback = context.Nvidia.ExportTrusted(inspector, cancellationToken); // 2026-12-12: the check reads the driver through the administrator-only route, never the user-token export, so a file a user's program wrote can't confirm an import that didn't take
        if (readback.Content is null)
        {
            return (StepState.Failed, $"The import ran, but couldn't be read back to check it: {readback.Error} File: {file}", null);
        }

        var missing = NipFile.Missing(portable.Profiles, NipFile.Parse(NipFile.Decode(readback.Content)));
        if (missing.Count == 0)
        {
            return (StepState.Done, $"Imported and checked {NipFile.SettingCount(portable.Profiles)} setting(s) of {file}", profile.Id);
        }

        return (StepState.Failed, $"{missing.Count} setting(s) aren't in place after the import: {string.Join(", ", missing.Take(8))}"
            + (missing.Count > 8 ? ", …" : "") + ". The installed driver may not know a setting, and NVIDIA Profile Inspector then skips it without saying so."
            + $" File: {file}", profile.Id);
    }

    private static ProfileInspector UpgradeInspector(SetupContext context, ProfileInspector old, Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        if (context.Apps.ById("nvpi") is not { } package)
        {
            return old;
        }

        context.Installer.Upgrade([package], (p, line) => onProgress?.Invoke(StepKind.NvidiaBackup, $"{p.Name}: {line.Trim()}"), cancellationToken);
        return context.Nvidia.FindProfileInspector() ?? old;
    }

    private static ProfileInspector? Inspector(SetupContext context, List<InstallOutcome> installs, Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        if (context.Nvidia.FindProfileInspector() is { } found)
        {
            return found;
        }

        if (context.Apps.ById("nvpi") is not { } package)
        {
            return null;
        }

        installs.AddRange(Install(context, [package], StepKind.NvidiaBackup, onProgress, cancellationToken));
        return context.Nvidia.FindProfileInspector();
    }

    private static IReadOnlyList<InstallOutcome> Install(SetupContext context, IReadOnlyList<AppPackage> packages, StepKind kind,
        Action<StepKind, string>? onProgress, CancellationToken cancellationToken)
    {
        // What to skip is decided from the state now, not from when the plan was shown.
        var plan = context.Installer.BuildPlan(packages);
        return context.Installer.Install(plan, skipInstalled: true, (package, line) => onProgress?.Invoke(kind, $"{package.Name}: {line.Trim()}"), cancellationToken);
    }

    /// <summary>
    /// A step's state from its installs (product quality, Phase 1): every outcome class is counted in the detail (none is dropped, so a manual or unconfirmed
    /// install isn't hidden), and a step where some apps were installed and others weren't is <see cref="StepState.Partial"/>, not "failed" (which would hide
    /// what was done) and not "done" (which would hide what wasn't).
    /// </summary>
    private static (StepState, string, string?) Summarise(IReadOnlyList<InstallOutcome> outcomes, string noun)
    {
        var installed = outcomes.Count(o => o.Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired);
        var already = outcomes.Count(o => o.Status == InstallStatus.AlreadyInstalled);
        var failed = outcomes.Count(o => o.Status is InstallStatus.Failed or InstallStatus.WingetUnavailable);
        var unconfirmed = outcomes.Count(o => o.Status == InstallStatus.NotConfirmed);
        var manual = outcomes.Count(o => o.Status is InstallStatus.Manual or InstallStatus.Blocked); // D-106: not started here on purpose, installed by hand
        var cancelled = outcomes.Count(o => o.Status == InstallStatus.Cancelled);
        var parts = new List<string> { $"{installed} {noun}(s) installed", $"{already} already there" };
        parts.AddRange(new[] { (unconfirmed, "not confirmed after winget's success"), (manual, "to install by hand"), (cancelled, "cancelled"), (failed, "failed") }
            .Where(p => p.Item1 > 0).Select(p => $"{p.Item1} {p.Item2}"));
        var detail = string.Join(", ", parts) + ".";
        var notDone = failed + unconfirmed + cancelled;
        var state = notDone == 0 ? StepState.Done
            : installed + already > 0 ? StepState.Partial
            : StepState.Failed;
        return (state, detail, null);
    }

    /// <summary>The kinds of the first steps (runtimes, apps, Windows) an earlier sitting of this setup recorded as unfinished.</summary>
    private static HashSet<StepKind> MarkedUnfinished(PendingSetup setup, SetupStore store)
    {
        try
        {
            return store.ReadRunRecord(setup.RunId) is { } json
                ? [.. SetupRun.FromJson(json).SetupSteps.Where(s => s.Kind < StepKind.NvidiaBackup && s.State is StepState.Pending or StepState.Waiting).Select(s => s.Kind)]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return [];
        }
    }
}
