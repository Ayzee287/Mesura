using Mesura.Cli.Apps;
using Mesura.Core.Apps;
using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Platform.Windows;
using Mesura.Platform.Windows.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Apps;
using Mesura.Setup.Windows.Profiles;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Cli.Setup;

/// <summary>
/// The <c>profile</c> and <c>history</c> verbs. <c>profile run</c> previews a setup profile (apps to install, settings
/// to import) and, with <c>--apply</c>, runs it and records the run; <c>history</c> lists and shows recorded runs.
/// </summary>
internal static class ProfileCli
{
    public const string Usage = """
          mesura profile save --out <name.profile.json>
          mesura profile run --in <profile.json> [--remove-app <package>]... [--confirm <operation>]... [--apply]
          mesura history list
          mesura history show --id <run id>
        """;

    public const string Help = """
        profile save     Reads this PC (read-only) and saves it as a profile: the catalog apps installed
                         here, the Windows operations applied here through Mesura (others that are in place
                         are named and left out), and an export of the supported apps'
                         settings as <name>.settings.json beside the profile. An app that was never here
                         is not saved as removed; the apps Mesura removed here are listed in the file by
                         name. The app saves the NVIDIA configuration too.
        profile run      Reads a setup profile and previews it: the apps it would install or skip, the
                         settings its config bundle would import and the Windows operations it would
                         apply. A level it names (Mesura Reference, Maximum performance; Maximum when
                         it names both) is planned for this PC's hardware with the level's defaults,
                         and its single operations obey the hardware conditions a level puts on them;
                         what is left out here is listed with the reason. Operations this version
                         retired are named and never applied. With --apply it installs the apps,
                         imports the settings (apps that are running are skipped), applies the Windows
                         operations, and records the run. Re-running a profile is safe: done steps are
                         skipped.
                         It never removes an app on its own: the preview lists the apps that were
                         removed on the other PC and are installed here, and only those named with
                         --remove-app (once per app, by package name) are removed. A profile saved by
                         a Mesura before 1.1 can name services, features, tasks, power, network, boot and
                         memory settings nobody chose: those are listed and applied only when named with
                         --confirm (by operation id).
        history list     Lists the recorded runs (installs, imports, Windows changes, profiles), newest
                         first. Read-only.
        history show     Shows one recorded run step by step. Read-only.
        """;

    private const int Ok = 0;
    private const int Failed = 1;
    private const int UsageCode = 2;

    public static int RunProfile(string[] args)
    {
        if (args is ["save", "--out", var outPath])
        {
            return SaveProfile(outPath);
        }

        string? path = null;
        var apply = false;
        var removeApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (args is not ["run", ..])
        {
            Console.Error.WriteLine(Usage);
            return args.Length == 0 || args is ["--help"] or ["-h"] ? Ok : UsageCode;
        }

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--in" when i + 1 < args.Length:
                    path = args[++i];
                    break;
                case "--confirm" when i + 1 < args.Length:
                    confirmed.Add(args[++i]);
                    break;
                case "--remove-app" when i + 1 < args.Length:
                    removeApps.Add(args[++i]);
                    break;
                case "--apply":
                    apply = true;
                    break;
                default:
                    Console.Error.WriteLine($"profile: unexpected argument '{args[i]}'.");
                    return UsageCode;
            }
        }

        if (path is null)
        {
            Console.Error.WriteLine("profile run needs --in <profile.json>.");
            return UsageCode;
        }

        if (!AppsCli.TryLoadCatalog(out var catalog, out _) || !WindowsCli.TryLoadCatalog(out var windowsCatalog, out _))
        {
            return Failed;
        }

        SetupProfile profile;
        try
        {
            profile = SetupProfile.Parse(File.ReadAllText(path), catalog, windowsCatalog);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            Console.Error.WriteLine($"Could not read the profile: {e.Message}");
            return Failed;
        }

        var reader = new SystemStateReader(new SystemTools());
        var installer = AppDetectors.Installer(reader.User, reader.IsElevated);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        // A level the profile names is planned for this PC's hardware (0.9), so the hardware is read when it names one or names single operations a level
        // conditions; reading it costs a moment and changes nothing.
        var hardware = profile.WindowsPresets.Count > 0 || profile.Windows.Count > 0 || profile.RemovedApps.Count > 0 ? ProfilePlanCli.ReadHardware(reader) : null;
        var plan = ProfileRunner.Plan(profile, folder, catalog, installer, PlanningContext.Reading(windowsCatalog, hardware, reader), new SetupStore());
        var configurator = new WindowsConfigurator(reader, new WindowsWriter(reader.User, reader.Tools as SystemTools));

        Console.WriteLine($"Profile: {profile.Name}{(profile.Description.Length > 0 ? $" - {profile.Description}" : "")}{(profile.SavedWith is { } with ? $" (Mesura {with})" : "")}");
        if (profile.Nvidia is not null)
        {
            Console.WriteLine("Its NVIDIA configuration is taken over by the app (Backups > PC setup), not by this command.");
        }

        WriteResolution(plan);
        if (!ProcessUser.Is(reader.User, reader.IsElevated) && (plan.Bundle is not null || plan.BundleError is not null))
        {
            // App settings live in this process account's profile, which isn't the signed-in user's: leave them out.
            Console.Error.WriteLine($"App settings are skipped: Mesura runs as {ProcessUser.Account}, not as the signed-in user"
                + $" ({(reader.User.Resolved ? reader.User.Account : "unknown")}), so the settings it could write would be that account's. Run it as that user to restore them.");
            plan = plan with { Bundle = null, Ports = [], BundleError = null };
        }
        // A missing settings file stops a run (it would import nothing and look done), but a preview still shows the
        // apps and Windows settings, with the problem in step 2.
        if (plan.BundleError is not null && apply)
        {
            Console.Error.WriteLine(plan.BundleError + " Put a readable settings file beside the profile, then run it again.");
            return Failed;
        }

        // A name the plan doesn't offer is refused before anything starts, rather than skipped: whoever typed it expects that app to go. One that is already gone is done, so a run can be repeated.
        var notOffered = removeApps.Where(app => !plan.Removals.Any(r => r.State is RemovalState.CanRemove or RemovalState.NotHere && r.Package.Equals(app, StringComparison.OrdinalIgnoreCase))).ToList();
        if (notOffered.Count > 0)
        {
            Console.Error.WriteLine($"profile: --remove-app {string.Join(", ", notOffered)}: not an app this profile offers to remove here (see its preview). Nothing was changed.");
            return UsageCode;
        }

        // One that isn't uncertain here (in place already, or applied anyway) needs no confirmation; one the file doesn't name is a mistake in the command.
        var notNamed = confirmed.Where(id => !profile.Windows.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (notNamed.Count > 0)
        {
            Console.Error.WriteLine($"profile: --confirm {string.Join(", ", notNamed)}: this profile doesn't name it. Nothing was changed.");
            return UsageCode;
        }

        // Two of its Windows operations setting one setting two ways would both be refused at the end of the run, after
        // the apps and settings steps: say so up front, and don't start the run.
        var conflicts = WindowsConfigurator.Conflicts(plan.Windows, reader);
        var conflictText = "The profile's Windows settings set one setting two ways; remove one of each pair:"
            + string.Concat(conflicts.Select(c => Environment.NewLine + "  " + c));
        if (conflicts.Count > 0 && apply)
        {
            Console.Error.WriteLine(conflictText);
            return Failed;
        }

        if (!apply)
        {
            Console.WriteLine("Preview (nothing changed).");
            Console.WriteLine("1. Apps:");
            if (plan.WingetMissing)
            {
                Console.WriteLine("  winget isn't available, so install state can't be read and nothing can be installed. Install App Installer, then run again.");
            }

            SetupOutput.WritePlan(plan.Apps, skipInstalled: true, plan.InstalledEarlier, installer.BlockedHere);
            Console.WriteLine("2. Settings (as they would import right now; apps installed in step 1 may need a first start):");
            if (plan.BundleError is not null)
            {
                Console.WriteLine($"  {plan.BundleError} The profile can't run until its settings file beside it can be read.");
            }
            else if (plan.Bundle is null)
            {
                Console.WriteLine("  (none in this profile)");
            }
            else
            {
                SetupOutput.WriteConfig(ProfileRunner.PreviewConfig(plan), preview: true);
            }
            Console.WriteLine("3. Windows settings:");
            SetupOutput.WriteScope(reader);
            if (plan.Windows.Count == 0)
            {
                Console.WriteLine("  (none selected)");
            }

            SetupOutput.WriteWindowsPreview(configurator.Preview(plan.Windows), reader.IsElevated);
            if (conflicts.Count > 0)
            {
                Console.WriteLine(conflictText);
            }

            foreach (var uncertain in plan.Uncertain)
            {
                Console.WriteLine($"  {uncertain.Id}: " + (confirmed.Contains(uncertain.Id) ? "will be applied (named with --confirm)"
                    : $"not applied: an older Mesura saved it without knowing whether anybody chose it; add --confirm {uncertain.Id} to apply it"));
            }

            Console.WriteLine("4. Apps to remove:");
            WriteRemovals(plan, removeApps);
            Console.WriteLine(plan.BundleError is null && conflicts.Count == 0
                ? "Re-run with --apply to run the profile."
                : "Fix what is named above, then re-run with --apply.");
            return plan.BundleError is null && conflicts.Count == 0 ? Ok : Failed;
        }

        using var lease = WriteLockCli.Enter("profile run"); // 1.0 F0 (F0-03): the whole run is one transaction
        if (lease is null)
        {
            return WriteLockCli.Busy;
        }

        RecoveryCli.Run(reader);
        Console.WriteLine("Running.");
        SetupOutput.WritePlan(plan.Apps, skipInstalled: true, plan.InstalledEarlier, installer.BlockedHere);
        var run = SetupOutput.WithCancel((progress, token) =>
            ProfileRunner.Run(plan, installer, new SetupStore(), () => DateTimeOffset.UtcNow, progress, token, configurator, removeApps: removeApps, confirmed: confirmed));
        Write(run);
        SetupOutput.WriteFollowUps(run, catalog);
        if (plan.Uncertain.Where(o => !confirmed.Contains(o.Id)).Select(o => o.Id).ToList() is { Count: > 0 } notConfirmed)
        {
            Console.WriteLine($"Not applied, saved by an older Mesura without knowing whether anybody chose it (--confirm applies it): {string.Join(", ", notConfirmed)}.");
        }

        if (plan.Removals.Where(r => r.State == RemovalState.CanRemove && !removeApps.Contains(r.Package)).Select(r => r.Package).ToList() is { Count: > 0 } kept)
        {
            Console.WriteLine($"Left installed, not named with --remove-app: {string.Join(", ", kept)}.");
        }

        Console.Error.WriteLine(run.ChangedNothing
            ? "Everything in the profile is already in place; nothing needed doing, so nothing was recorded."
            : $"Recorded as history run {run.Id}." + RevertHint(run));
        return run.Ok ? Ok : Failed;
    }

    /// <summary>Saves this PC as a profile plus its settings bundle, side by side (read-only on the PC itself).</summary>
    private static int SaveProfile(string outPath)
    {
        if (!AppsCli.TryLoadCatalog(out var catalog, out _) || !WindowsCli.TryLoadCatalog(out var windowsCatalog, out _))
        {
            return Failed;
        }

        var full = Path.GetFullPath(outPath);
        var folder = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(folder))
        {
            Console.Error.WriteLine($"The folder {folder} doesn't exist.");
            return Failed;
        }

        var file = Path.GetFileName(full);
        var stem = file.EndsWith(".profile.json", StringComparison.OrdinalIgnoreCase) ? file[..^".profile.json".Length] : Path.GetFileNameWithoutExtension(file);
        var bundleName = stem + ".settings.json";
        var reader = new SystemStateReader(new SystemTools());
        var sameUser = ProcessUser.Is(reader.User, reader.IsElevated);
        if (!sameUser)
        {
            Console.Error.WriteLine($"App settings aren't saved: Mesura runs as {ProcessUser.Account}, not as the signed-in user, so the settings it could read would be that account's.");
        }

        // No outcome is named here, so no level is recorded and the hardware isn't needed to judge one.
        var capture = ProfileRunner.Capture(stem, bundleName, catalog, AppDetectors.Installer(reader.User, reader.IsElevated), windowsCatalog,
            reader, hardware: null, SetupRun.Stamp(DateTimeOffset.UtcNow), includeSettings: sameUser, history: new SetupStore(), savedWith: Program.ShortVersion);
        if (!capture.Profile.SelectsAnything)
        {
            Console.Error.WriteLine("Nothing to save: no catalog app is installed, no Windows operation is applied and no app settings were found.");
            return Failed;
        }

        if (capture.BundleJson is { } bundle)
        {
            LocalStore.WriteUserExport(Path.Combine(folder, bundleName), System.Text.Encoding.UTF8.GetBytes(bundle));
        }

        LocalStore.WriteUserExport(full, System.Text.Encoding.UTF8.GetBytes(capture.Profile.ToJson()));
        Console.WriteLine($"Profile: {full}");
        if (capture.BundleJson is not null)
        {
            Console.WriteLine($"Settings: {Path.Combine(folder, bundleName)} ({string.Join(", ", capture.Settings.Select(s => s.Port.AppName))})");
        }

        Console.WriteLine($"Apps ({capture.Profile.Apps.Count}): {string.Join(", ", capture.Profile.Apps).DefaultIfEmpty("none")}");
        Console.WriteLine($"Windows operations ({capture.Profile.Windows.Count}): {string.Join(", ", capture.Profile.Windows).DefaultIfEmpty("none")}");
        Console.WriteLine($"Apps removed through Mesura ({capture.Profile.RemovedApps.Count}): {string.Join(", ", capture.Profile.RemovedApps).DefaultIfEmpty("none")}");
        if (capture.NotChosen.Count > 0)
        {
            Console.WriteLine($"Not saved, in place but not set with Mesura: {string.Join(", ", capture.NotChosen.Select(o => o.Id))}");
        }

        if (capture.AppsUnread)
        {
            Console.Error.WriteLine("Which apps are installed couldn't be read (winget isn't available), so the profile names none.");
        }

        return Ok;
    }

    public static int RunHistory(string[] args)
    {
        var store = new SetupStore();
        if (args is ["list"] or ["show", ..])
        {
            RecoveryCli.Run(new SystemStateReader(new SystemTools()), store); // an unfinished run becomes a record before the history is shown
        }

        switch (args)
        {
            case ["list"]:
                var ids = store.ListRuns();
                if (ids.Count == 0)
                {
                    Console.WriteLine($"No runs recorded yet ({store.HistoryFolder}).");
                }

                foreach (var id in ids)
                {
                    var run = TryRead(store, id);
                    Console.WriteLine(run is null
                        ? $"{id}  (unreadable record)"
                        : $"{id}  {StepWords.Run(RunFollowUp.Status(run)),-15}  {run.ProfileName ?? run.Operation}  " +
                          $"apps: {SetupOutput.Summary(run.Apps).DefaultIfEmpty("-")}  config: {run.Config.Count} app(s)  " +
                          $"windows: {run.WindowsSteps.Count(w => w.Changes.Count > 0)} changed");
                }

                return Ok;
            case ["show", "--id", var runId]:
                var shown = TryRead(store, runId);
                if (shown is null)
                {
                    Console.Error.WriteLine($"No readable run '{runId}' (see 'history list').");
                    return Failed;
                }

                Console.WriteLine($"{shown.Id}: {shown.Operation}{(shown.ProfileName is null ? "" : $" '{shown.ProfileName}'")}, {shown.StartedUtc} to {shown.FinishedUtc}"
                    + $" ({StepWords.Run(RunFollowUp.Status(shown))})");
                Write(shown);
                SetupOutput.WriteFollowUps(shown);
                if (ChangeDriftModel.HasDriftableChanges(shown))
                {
                    // 1.0 F0 (F0-01): where each GPU setting and graphics token of the run stands now, read afresh in one pass; nothing is changed, whatever it finds.
                    _ = WindowsCli.TryLoadCatalog(out var trusted, out _);
                    Console.WriteLine("Now (read afresh; nothing is changed):");
                    foreach (var drift in ChangeDriftModel.ForRun(shown, new SystemStateReader(new SystemTools()).ForEvaluationPass(), trusted))
                    {
                        Console.WriteLine(ChangeDriftWords.CommandLine(drift));
                    }
                }
                if (shown.Config.Any(c => c.Written.Count > 0))
                {
                    Console.WriteLine($"Backups of replaced files: {Path.Combine(store.FindRunFolder(shown.Id)!, "backups")}");
                }

                if (RevertHint(shown) is { Length: > 0 } hint)
                {
                    Console.WriteLine(hint.Trim());
                }

                return Ok;
            default:
                Console.Error.WriteLine(Usage);
                return args.Length == 0 ? Ok : UsageCode;
        }
    }

    /// <summary>The apps the profile names for removal, directly or through a level: offered, kept and why. None goes without its own <c>--remove-app</c>.</summary>
    private static void WriteRemovals(Mesura.Setup.Windows.Profiles.ProfilePlan plan, HashSet<string> removeApps)
    {
        if (plan.Removals.Count == 0)
        {
            Console.WriteLine("  (none)");
        }

        foreach (var removal in plan.Removals)
        {
            Console.WriteLine($"  {removal.Package}: " + removal.State switch
            {
                RemovalState.CanRemove when removeApps.Contains(removal.Package) => "will be removed (named with --remove-app); its own data on this PC goes with it",
                RemovalState.CanRemove => $"removed on the other PC, installed here; it stays unless you add --remove-app {removal.Package}",
                RemovalState.NotHere => "not on this PC",
                RemovalState.NotSaid => "stays: the profile doesn't say it was removed on the other PC",
                _ => $"stays: it can't be checked here ({removal.Reason})",
            });
        }
    }

    /// <summary>
    /// What the profile's Windows part leaves out on this PC (0.9): a level set aside for another, the entries of its level that aren't for this hardware
    /// or couldn't be told, single operations a level's condition excludes, and operations this version retired.
    /// </summary>
    private static void WriteResolution(Mesura.Setup.Windows.Profiles.ProfilePlan plan)
    {
        if (plan.Resolution is { } resolution)
        {
            foreach (var id in resolution.SetAside)
            {
                Console.WriteLine($"Windows preset '{id}' is set aside: the profile names Maximum performance too, which holds everything it applies except its power plan.");
            }

            ProfilePlanCli.WriteNotHere(plan.NotHere, "Windows settings not applied on this PC (planned for its hardware):");
        }

        if (plan.Retired.Count > 0)
        {
            Console.WriteLine($"Retired in this version, never applied: {string.Join(", ", plan.Retired)} (what an earlier version applied with them can still be undone from history).");
        }

        // 1.0 F5 (F5-03): saved while an experimental switch was on; this build holds them back, so they are named, with why, and skipped.
        foreach (var id in plan.HeldBack)
        {
            Console.WriteLine($"Held back in this build, not applied: {id}. {Mesura.Core.GpuControl.GraphicsValidation.Sentence(id) ?? "It is not validated on real hardware yet (OD-5)."}");
        }
    }

    /// <summary>How to undo a run's Windows changes (only those: installed apps and imported settings stay), or empty.</summary>
    private static string RevertHint(SetupRun run) => run.WindowsSteps.Any(w => w.Changes.Count > 0)
        ? $" Undo its Windows changes with 'mesura windows revert --run {run.Id} --apply' (installed apps and imported settings stay)."
        : "";

    private static void Write(SetupRun run)
    {
        if (run.Apps.Count > 0)
        {
            Console.WriteLine("Apps:");
            SetupOutput.WriteInstalls(run.Apps);
            Console.WriteLine($"  {SetupOutput.Summary(run.Apps)}");
        }

        if (run.Config.Count > 0)
        {
            Console.WriteLine("Settings:");
            SetupOutput.WriteConfig(run.Config, preview: false);
        }

        if (run.WindowsSteps.Count > 0)
        {
            Console.WriteLine("Windows settings:");
            SetupOutput.WriteWindows(run.WindowsSteps);
        }
    }

    private static SetupRun? TryRead(SetupStore store, string id)
    {
        try
        {
            return store.ReadRunRecord(id) is { } json ? SetupRun.FromJson(json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static string DefaultIfEmpty(this string text, string fallback) => text.Length == 0 ? fallback : text;
}
