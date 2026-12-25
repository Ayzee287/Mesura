using Mesura.Core.Apps;
using Mesura.Core.Config;
using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.Setup.Windows.Profiles;

/// <summary>
/// What a profile resolves to on this machine, before anything runs: the app plan, the config bundle and the Windows
/// operations.
/// </summary>
/// <param name="BundleError">Why the profile's config bundle could not be read, if it couldn't; the apps still run.</param>
public sealed record ProfilePlan(
    SetupProfile Profile,
    IReadOnlyList<AppPlanItem> Apps,
    ConfigBundleFile? Bundle,
    IReadOnlyList<ConfigPortDefinition> Ports,
    string? BundleError,
    IReadOnlyList<WindowsOperation> Windows)
{
    /// <summary>
    /// Apps Mesura can't detect (Vencord) that an earlier Mesura run on this PC installed: their installers aren't run
    /// again on every re-run; the Apps tab runs one again on request.
    /// </summary>
    public IReadOnlySet<string> InstalledEarlier { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>winget isn't available, so no app state could be read and nothing can be installed.</summary>
    public bool WingetMissing => Apps.Where(a => a.Package.Detectable && a.Package.Source != AppSource.Manual).ToList() is { Count: > 0 } detectable
        && detectable.All(a => a.State == InstallState.Unknown);

    /// <summary>The words for an app the plan won't install because an earlier run did.</summary>
    public const string EarlierDetail =
        "An earlier Mesura run on this PC ran its installer and winget reported success; Mesura can't detect it, so its installer isn't run again (the Apps tab runs it again on request).";

    /// <summary>
    /// How the profile's Windows part was resolved for this PC (0.9): the plan of the level it names, the entries left out here with their reasons, the
    /// single operations a level's hardware condition excludes, and a level set aside for another (Reference when Maximum is named too).
    /// </summary>
    public WindowsResolution? Resolution { get; init; }

    /// <summary>Everything the Windows part leaves out on this PC, with the reason (empty when it names no level and nothing is excluded).</summary>
    public IReadOnlyList<Mesura.Core.Profiles.PlanEntry> NotHere => Resolution?.NotHere ?? [];

    /// <summary>
    /// The packaged apps the setup names, directly or through a level, and what may happen to each here. None of them is in <see cref="Windows"/>: an app is removed only when it is
    /// <see cref="RemovalState.CanRemove"/> and handed to <see cref="ProfileRunner.Run"/> as confirmed.
    /// </summary>
    public IReadOnlyList<AppRemoval> Removals { get; init; } = [];

    /// <summary>
    /// Settings of a file from an older Mesura that nobody may have chosen (<see cref="SetupProfile.UncertainWindows"/>) and that would change something here. They aren't in <see cref="Windows"/>:
    /// each is applied only when it is confirmed.
    /// </summary>
    public IReadOnlyList<WindowsOperation> Uncertain { get; init; } = [];

    /// <summary>Operations the file names that this version retired: never applied (<see cref="SetupProfile.RetiredWindows"/>).</summary>
    public IReadOnlyList<string> Retired => Profile.RetiredWindows;

    /// <summary>1.0 F5 (F5-03): operations the file names that this build holds back until their hardware validation: never applied (<see cref="SetupProfile.HeldBackWindows"/>).</summary>
    public IReadOnlyList<string> HeldBack => Profile.HeldBackWindows;
}

/// <summary>A profile read from this machine, the bundle to save beside it (or none), and what that bundle holds.</summary>
public sealed record ProfileCapture(SetupProfile Profile, string? BundleJson, IReadOnlyList<AppExport> Settings)
{
    /// <summary>Which listed apps are installed couldn't be read (winget isn't available), so the profile names none of them; said before it is saved.</summary>
    public bool AppsUnread { get; init; }

    /// <summary>Settings that are in place but weren't set with Mesura, so they aren't saved (<see cref="SetupProfile.NotChosen"/>); named before it is saved.</summary>
    public IReadOnlyList<WindowsOperation> NotChosen { get; init; } = [];
}

/// <summary>
/// Runs a setup profile with the existing operations, in order: install its apps (<see cref="AppInstallService"/>),
/// import its config bundle (<see cref="ConfigService"/>), apply its Windows operations
/// (<see cref="WindowsConfigurator"/>), then record the run in the history. It adds no logic of its own beyond that
/// order; each step reports exactly what its operation reported.
/// </summary>
public static class ProfileRunner
{
    /// <summary>
    /// Reads this machine into a profile (read-only): which catalog apps are installed, which Windows operations are
    /// applied, and an export of the supported apps' settings. Nothing is written; the caller saves the profile and,
    /// when there is one, the bundle beside it under <paramref name="bundleFileName"/>.
    /// </summary>
    /// <param name="outcome">
    /// The preset the user chose on Optimize, if any: recorded as the profile's Windows preset when it is still in
    /// place here (<see cref="SetupProfile.PresetSatisfied"/>), so the profile carries the intended outcome rather than
    /// only the settings this PC happened to apply.
    /// </param>
    /// <param name="includeSettings">
    /// Whether to export the apps' settings. The app passes false when it runs as another account than the signed-in
    /// user: the settings it could read would be that account's, not the user's.
    /// </param>
    /// <param name="nvidia">The NVIDIA driver configuration to carry (D032); <see cref="SetupProfile.NvidiaToSave"/>'s answer; none when none is given.</param>
    /// <param name="hardware">
    /// This PC's hardware profile, or <c>null</c> when it couldn't be read (0.9): whether the chosen level is in place is judged on the level as planned for
    /// this hardware (<see cref="LevelPlanning.InPlace"/>), so an entry for hardware the PC doesn't have doesn't keep it from counting.
    /// </param>
    /// <param name="history">This PC's history: which settings were chosen here and which apps were really removed, so that what only happens to be so isn't carried (<see cref="ChosenHere"/>).</param>
    /// <param name="savedWith">The version of this Mesura, kept in the file.</param>
    public static ProfileCapture Capture(
        string name, string bundleFileName, AppCatalog catalog, AppInstallService installer,
        WindowsCatalog windowsCatalog, ISystemReader reader, Mesura.Core.Hardware.HardwareProfile? hardware, string createdUtc, string? outcome = null,
        bool includeSettings = true, Mesura.Core.Nvidia.NvidiaDriverConfig? nvidia = null, SetupStore? history = null, string? savedWith = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(windowsCatalog);
        ArgumentNullException.ThrowIfNull(reader);

        var apps = installer.BuildPlan(catalog.Packages);
        var pass = reader.ForEvaluationPass(); // 1.0 F0 (F0-02): one pass for the preview
        var windows = windowsCatalog.Operations.Select(op => WindowsEvaluator.Evaluate(op, pass)).ToList();
        var evaluations = windows.GroupBy(w => w.Operation.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var planning = new PlanningContext(windowsCatalog, hardware, reader, id => evaluations.GetValueOrDefault(id));
        var export = ConfigService.Export(includeSettings ? ConfigCatalog.All : [], createdUtc);
        var settings = export.Apps.Where(a => a.Bundle.Values.Count > 0).ToList();
        var date = createdUtc.Length >= 10 ? createdUtc[..10] : createdUtc;
        var chosen = outcome is null ? null : windowsCatalog.PresetById(outcome);
        var runs = history?.ReadRuns();
        var chosenHere = runs is null ? null : ChosenHere.Operations(runs);
        var level = chosen is null ? null : LevelPlanning.SavedLevel(chosen, planning);
        var profile = SetupProfile.FromMachine(name, $"{SetupProfile.SavedOnPrefix}{date}.", apps, windows,
            settings.Count > 0 ? bundleFileName : null,
            level, nvidia, chosenHere, runs is null ? null : ChosenHere.RemovedApps(runs, reader)) with { SavedWith = savedWith };
        return new ProfileCapture(profile, settings.Count > 0 ? export.BundleJson : null, settings)
        {
            NotChosen = chosenHere is null ? [] : SetupProfile.NotChosen(windows, level, chosenHere),
            AppsUnread = apps.Where(a => a.Package.Detectable && a.Package.Source != AppSource.Manual).ToList() is { Count: > 0 } detectable && detectable.All(a => a.State == InstallState.Unknown),
        };
    }

    /// <param name="windows">
    /// What the Windows part is planned from on this PC (0.9): the catalog, the hardware profile (<c>null</c> when unread: entries for some hardware are then
    /// left alone) and the reader. A level the profile names is planned with its defaults (<see cref="SetupProfile.ResolveWindows"/>), never its whole list.
    /// </param>
    /// <param name="history">This PC's history, to find undetectable apps an earlier run installed (null: none known).</param>
    public static ProfilePlan Plan(
        SetupProfile profile, string profileFolder, AppCatalog catalog, AppInstallService installer, PlanningContext windows,
        SetupStore? history = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(windows);

        var apps = installer.BuildPlan(profile.ResolveApps(catalog));
        var resolution = profile.ResolveWindows(windows);
        var (settings, removals) = AppRemoval.Split(profile, resolution, windows);
        var doubtful = profile.UncertainWindows(windows.Catalog).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<WindowsOperation> operations = [.. settings.Where(o => !doubtful.Contains(o.Id))];
        IReadOnlyList<WindowsOperation> uncertain = [.. settings.Where(o => doubtful.Contains(o.Id)
            && WindowsEvaluator.Evaluate(o, windows.Reader).State is OperationState.NotApplied or OperationState.Partial)];
        var earlier = history is null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : InstalledEarlier(history, apps);
        if (profile.ConfigBundle is null)
        {
            return new ProfilePlan(profile, apps, null, [], null, operations) { InstalledEarlier = earlier, Resolution = resolution, Removals = removals, Uncertain = uncertain };
        }

        var path = Path.GetFullPath(Path.Combine(profileFolder, profile.ConfigBundle));
        try
        {
            var bundle = ConfigBundleFile.Load(File.ReadAllText(path));
            var ports = profile.ResolveConfigPorts().Where(p => bundle.ForApp(p.Id) is not null).ToList();
            return new ProfilePlan(profile, apps, bundle, ports, null, operations) { InstalledEarlier = earlier, Resolution = resolution, Removals = removals, Uncertain = uncertain };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return new ProfilePlan(profile, apps, null, [], $"Could not read the config bundle '{profile.ConfigBundle}': {e.Message}", operations)
            {
                InstalledEarlier = earlier,
                Resolution = resolution,
                Removals = removals,
                Uncertain = uncertain,
            };
        }
    }

    /// <summary>
    /// The undetectable apps among <paramref name="apps"/> whose installer a recorded run on this PC (an install or a profile run) ran with winget reporting
    /// success. Since product quality Phase 1 (MQ-05) such an install is recorded as <see cref="InstallStatus.NotConfirmed"/> (Mesura can't see the app), and
    /// that record still counts here: it is the same evidence the run had before, now named for what it is. The history lives in this user's local app data,
    /// so a fresh install starts with none.
    /// </summary>
    private static HashSet<string> InstalledEarlier(SetupStore history, IReadOnlyList<AppPlanItem> apps)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Only an app whose state is really unknown: one with its own detector (Vencord) that reads "not installed" is
        // run again, since that is the truth (a Discord update removed the patch).
        var undetectable = apps.Where(a => a.State == InstallState.Unknown && !a.Package.Detectable && a.Package.Source != AppSource.Manual)
            .Select(a => a.Package.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (undetectable.Count == 0)
        {
            return found;
        }

        foreach (var id in history.ListRuns())
        {
            try
            {
                if (history.ReadRunRecord(id) is not { } json)
                {
                    continue;
                }

                found.UnionWith(SetupRun.FromJson(json).Apps
                    .Where(a => undetectable.Contains(a.AppId) && a.Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired or InstallStatus.NotConfirmed)
                    .Select(a => a.AppId));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                // An unreadable record says nothing either way.
            }
        }

        return found;
    }

    /// <summary>What the config step would do now, without writing anything.</summary>
    /// <param name="locate">Where each app's config files are (tests pass temporary files); the real locations by default.</param>
    public static IReadOnlyList<ConfigImportOutcome> PreviewConfig(
        ProfilePlan plan, Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Bundle is null ? [] : ConfigService.Import(plan.Bundle, plan.Ports, store: null, runId: null, locate);
    }

    /// <summary>
    /// Installs the plan's apps, imports its config, applies its Windows operations (when a configurator is given) and
    /// writes the run to the history. If the install is cancelled nothing after it starts. An app a fresh install has
    /// just started is skipped by the config step (its settings would be overwritten on exit) and is reported so;
    /// re-running the profile then applies it, since every step is idempotent. A re-run that finds everything already
    /// done changes nothing and isn't recorded (<see cref="SetupRun.ChangedNothing"/>), so History holds only runs that
    /// did something or still need something.
    /// </summary>
    /// <param name="locate">Where each app's config files are (tests pass temporary files); the real locations by default.</param>
    /// <param name="isRunning">Whether an app's process runs (tests decide); the real check by default.</param>
    /// <param name="record">
    /// Whether to write the run to the history here. The app passes false and records it itself, so a failed write is
    /// reported beside the run's outcome instead of losing it.
    /// </param>
    /// <param name="removeApps">
    /// The packaged apps the user confirmed for removal in this very preview, by package name. Only those the plan says can go are removed; without it none is, whatever the file names.
    /// </param>
    /// <param name="confirmed">The settings of <see cref="ProfilePlan.Uncertain"/> the user confirmed, by operation id. Anything else in it is ignored.</param>
    public static SetupRun Run(
        ProfilePlan plan,
        AppInstallService installer,
        SetupStore store,
        Func<DateTimeOffset> clock,
        Action<AppPackage, string>? onProgress,
        CancellationToken cancellationToken,
        WindowsConfigurator? windows = null,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null,
        Func<string, bool>? isRunning = null,
        bool record = true,
        IReadOnlySet<string>? removeApps = null,
        IReadOnlySet<string>? confirmed = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);

        var started = clock();
        var id = store.NewRunId(started, "profile");
        var journal = new RunJournalFile(store, id, "profile", started); // one for the whole run: app settings and Windows changes
        // An undetectable app an earlier run installed isn't run again; it is reported in its place, in plan order.
        var ran = installer.Install([.. plan.Apps.Where(a => !plan.InstalledEarlier.Contains(a.Package.Id))], skipInstalled: true, onProgress, cancellationToken)
            .ToDictionary(o => o.AppId, StringComparer.OrdinalIgnoreCase);
        var installs = plan.Apps.Select(a => ran.TryGetValue(a.Package.Id, out var outcome)
            ? outcome
            : new InstallOutcome(a.Package.Id, a.Package.WingetId, InstallStatus.AlreadyInstalled, ProfilePlan.EarlierDetail)).ToList();
        var settingsLeftOut = plan.Bundle is not null && plan.Ports.Count > 0 && cancellationToken.IsCancellationRequested;
        var config = plan.Bundle is null || settingsLeftOut
            ? []
            : ConfigService.Import(plan.Bundle, plan.Ports, store, id, locate, isRunning, journal);
        IReadOnlyList<WindowsOperation> operations = [.. plan.Windows.Where(o => o.AppxSettings.Count == 0), .. plan.Uncertain.Where(o => confirmed?.Contains(o.Id) == true),
            .. AppRemoval.Confirmed(plan.Removals, removeApps ?? new HashSet<string>())];
        var windowsSteps = windows is null || operations.Count == 0 || cancellationToken.IsCancellationRequested
            ? []
            : windows.Apply(operations, cancellationToken, journal);

        var run = SetupRun.Create(id, "profile", plan.Profile.Name, SetupRun.Stamp(started), SetupRun.Stamp(clock()), installs, config, windowsSteps) with
        {
            Stopped = settingsLeftOut || (windows is not null && SetupRun.LeftOut(operations, windowsSteps)) ? true : null,
        };
        if (record && !run.ChangedNothing)
        {
            store.WriteRunRecord(id, run.ToJson());
        }

        return run;
    }
}
