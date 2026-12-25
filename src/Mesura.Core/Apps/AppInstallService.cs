namespace Mesura.Core.Apps;

/// <summary>The result of launching one winget command: whether it started, its exit code and its captured output.</summary>
public sealed record WingetRunResult(bool Launched, int ExitCode, string Output = "", string Refusal = "")
{
    public static readonly WingetRunResult NotLaunched = new(false, 0);

    /// <summary>winget wasn't started on purpose: the user it would run as can't be established (the reason says why).</summary>
    public static WingetRunResult Refused(string reason) => new(false, 0, "", reason);
}

/// <summary>
/// Launches winget. The one implementation (<c>WingetRunner</c> in the platform layer) owns the process launch;
/// this abstraction keeps the install sequencing in <see cref="AppInstallService"/> pure and testable.
/// </summary>
public interface IWingetRunner
{
    /// <summary>Whether winget is present and runnable on this machine.</summary>
    bool IsAvailable();

    /// <summary>
    /// Why the last availability check didn't start winget on purpose (the user it would run as couldn't be established,
    /// or Windows wouldn't start it as that user), or empty when winget simply isn't there or runs.
    /// </summary>
    string Refusal => "";

    /// <summary>Runs <c>winget list --exact --id</c> for one package. Safe to call concurrently.</summary>
    WingetRunResult List(AppPackage package);

    /// <summary>Runs <c>winget install</c> for a package, streaming output lines to <paramref name="onOutput"/>.</summary>
    WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken);

    /// <summary>Runs <c>winget list --exact --id --upgrade-available</c> for one package: whether winget offers a newer version. Safe to call concurrently.</summary>
    WingetRunResult ListUpgradeAvailable(AppPackage package) => WingetRunResult.NotLaunched;

    /// <summary>Runs <c>winget upgrade --exact --id</c> for one package, streaming output lines to <paramref name="onOutput"/>.</summary>
    WingetRunResult Upgrade(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => WingetRunResult.NotLaunched;

    /// <summary>
    /// Runs <c>winget uninstall --exact --id</c> for one package, streaming output lines to <paramref name="onOutput"/>. Refused (not launched, with the
    /// reason) unless Mesura runs as administrator: an uninstaller run without it fails or silently does nothing.
    /// </summary>
    WingetRunResult Uninstall(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => WingetRunResult.NotLaunched;

    /// <summary>
    /// Whether the installer for this package would run with an administrator token: the token of the process winget would be started with (Mesura's own, or the
    /// signed-in user's from the desktop shell). <c>null</c> when that can't be told (winget would be refused, or the shell's token couldn't be read). Product quality MQ-03.
    /// </summary>
    bool? InstallerSeesAdministrator(AppPackage package) => null;
}

/// <summary>
/// Detects which applications are installed and installs a chosen set, one at a time, isolating each so one failure or
/// a cancellation never breaks the rest of the batch. It holds no package data of its own (<see cref="AppCatalog"/>)
/// and launches nothing directly (<see cref="IWingetRunner"/>).
/// </summary>
public sealed class AppInstallService
{
    private readonly IWingetRunner _winget;
    private readonly IReadOnlyDictionary<string, Func<InstallState>> _detectors;

    /// <summary>
    /// The folder the user chose for a package (read when its install starts, so a choice made after the plan was built still counts); consulted only
    /// for a package whose installer takes one (<see cref="AppPackage.InstallLocation"/>).
    /// </summary>
    public Func<AppPackage, string?>? InstallFolderFor { get; set; }

    /// <param name="detectors">
    /// Detectors by name (<see cref="AppPackage.Detector"/>) for apps winget can't see; each reads the app's own files.
    /// </param>
    public AppInstallService(IWingetRunner winget, IReadOnlyDictionary<string, Func<InstallState>>? detectors = null)
    {
        _winget = winget ?? throw new ArgumentNullException(nameof(winget));
        _detectors = detectors ?? new Dictionary<string, Func<InstallState>>();
    }

    /// <summary>
    /// Why winget was refused rather than missing, when it was (another account, the Secondary Logon service off), so
    /// the app shows that reason instead of "winget isn't available"; empty otherwise.
    /// </summary>
    public string WingetRefusal => _winget.Refusal;

    /// <summary>The marker in an install's detail when <see cref="BlockedHere"/> stopped it (the window words it from this; the record keeps the English sentence).</summary>
    public const string ElevatedEverywhere = "(administrator token for every program here)";

    /// <summary>
    /// Product quality MQ-03: the package's installer refuses administrator rights (<see cref="AppPackage.ElevationProhibited"/>) and on this PC it would get them
    /// anyway, because the user's own programs run with an administrator token (User Account Control off, or the built-in Administrator unfiltered). winget would
    /// refuse it with <c>0x8A150056</c>; Mesura says so before anything is started. Unknown counts as not blocked: winget's own answer then stands.
    /// </summary>
    public bool BlockedHere(AppPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return package.ElevationProhibited && package.Source != AppSource.Manual && _winget.InstallerSeesAdministrator(package) == true;
    }

    /// <summary>Why <see cref="BlockedHere"/> stops a package, in English (the record and the command line; the window words it from <see cref="ElevatedEverywhere"/>).</summary>
    public static string BlockedDetail(AppPackage package) =>
        $"{package.Name}'s installer refuses to run with administrator rights (winget 0x8A150056), and on this PC the programs you start run with them "
        + $"(User Account Control is off, or this is the built-in Administrator account) {ElevatedEverywhere}. Nothing was started. Install it from the vendor's site, "
        + "or turn User Account Control on and sign in again.";

    /// <summary>Whether this package's state can be read: by winget, or by its own detector.</summary>
    public bool CanDetect(AppPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return HasDetector(package) || (package.Source != AppSource.Manual && package.Detectable);
    }

    private bool HasDetector(AppPackage package) => package.Detector.Length > 0 && _detectors.ContainsKey(package.Detector);

    /// <summary>
    /// Detects the install state of each package with one exact-id <c>winget list</c> each, a few at a time. A per-id
    /// query is used rather than one full list because only it correlates apps installed outside winget (Brave and
    /// Discord installers, for example) with their winget ids. Everything is <see cref="InstallState.Unknown"/> if
    /// winget is unavailable.
    /// </summary>
    public IReadOnlyList<AppPlanItem> BuildPlan(IEnumerable<AppPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var distinct = packages.DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var items = new AppPlanItem[distinct.Count];

        var wingetAvailable = distinct.Any(p => !HasDetector(p) && p.Source != AppSource.Manual && p.Detectable) && _winget.IsAvailable();
        Parallel.For(0, distinct.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var package = distinct[i];
            if (HasDetector(package))
            {
                items[i] = Detect(package);
            }
            else if (package.Source == AppSource.Manual || !package.Detectable)
            {
                items[i] = new AppPlanItem(package, InstallState.Unknown, UnknownReason.NotDetectable);
            }
            else if (!wingetAvailable)
            {
                // winget is "not available" either because it isn't there, or because it could not be started as the user the app belongs to (the runner says which).
                var refusal = _winget.Refusal;
                items[i] = new AppPlanItem(package, InstallState.Unknown, refusal.Length > 0 ? UnknownReason.NotStarted : UnknownReason.NoWinget, refusal);
            }
            else
            {
                var (state, reason, technical) = WingetOutput.Diagnose(_winget.List(package), package.WingetId);
                items[i] = new AppPlanItem(package, state, reason, technical);
            }
        });

        return items;
    }

    private AppPlanItem Detect(AppPackage package)
    {
        try
        {
            return new AppPlanItem(package, _detectors[package.Detector]());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The app's files couldn't be read: unknown, never "not installed".
            return new AppPlanItem(package, InstallState.Unknown, UnknownReason.DetectorFailed, e.Message);
        }
    }

    /// <summary>
    /// Asks winget, once per app, whether a newer version is offered, for the installed apps Mesura updates
    /// (<see cref="AppPackage.Upgradable"/>) and for no others: an app that updates itself, or isn't installed, gets no answer and so no
    /// update action. Needs winget; <see cref="UpdateState.Unknown"/> for each if it is unavailable.
    /// </summary>
    public IReadOnlyList<UpdateCheck> FindUpdates(IEnumerable<AppPlanItem> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var candidates = plan
            .Where(i => i.State == InstallState.Installed && i.Package.Upgradable && i.Package.Source != AppSource.Manual)
            .Select(i => i.Package)
            .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0)
        {
            return [];
        }

        var wingetAvailable = _winget.IsAvailable();
        var checks = new UpdateCheck[candidates.Count];
        Parallel.For(0, candidates.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            checks[i] = wingetAvailable ? CheckUpdate(candidates[i]) : new UpdateCheck(candidates[i], UpdateState.Unknown);
        });
        return checks;
    }

    private UpdateCheck CheckUpdate(AppPackage package)
    {
        try
        {
            return WingetOutput.ParseUpgradeAvailable(package, _winget.ListUpgradeAvailable(package));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new UpdateCheck(package, UpdateState.Unknown); // one app's failed question must not break the rest
        }
    }

    /// <summary>
    /// Updates each package in order, one at a time, isolating failures like <see cref="Install"/>. A package Mesura doesn't update is refused
    /// without running anything. A success from winget is checked: after it, winget is asked once more whether an update is still offered, and
    /// if one is, the app is reported as not updated rather than trusting the exit code (an installer can exit 0 and leave the old version, for
    /// example waiting for a restart or for the app to close). <paramref name="onProgress"/> receives each package before it starts and each meaningful output line.
    /// </summary>
    public IReadOnlyList<InstallOutcome> Upgrade(
        IReadOnlyList<AppPackage> packages,
        Action<AppPackage, string>? onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packages);

        var wingetAvailable = _winget.IsAvailable();
        var outcomes = new List<InstallOutcome>();
        foreach (var package in packages)
        {
            outcomes.Add(UpgradeOne(package, wingetAvailable, onProgress, cancellationToken));
        }

        return outcomes;
    }

    /// <summary>
    /// Uninstalls each package in order, one at a time, isolating failures like <see cref="Install"/>. A package Mesura doesn't uninstall is refused
    /// without running anything. A success from winget is checked: afterwards winget is asked whether the app is still installed, and if it is,
    /// the app is reported as not uninstalled rather than trusting the exit code.
    /// </summary>
    public IReadOnlyList<InstallOutcome> Uninstall(
        IReadOnlyList<AppPackage> packages,
        Action<AppPackage, string>? onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packages);

        var wingetAvailable = _winget.IsAvailable();
        var outcomes = new List<InstallOutcome>();
        foreach (var package in packages)
        {
            outcomes.Add(UninstallOne(package, wingetAvailable, onProgress, cancellationToken));
        }

        return outcomes;
    }

    private InstallOutcome UninstallOne(AppPackage package, bool wingetAvailable, Action<AppPackage, string>? onProgress, CancellationToken cancellationToken)
    {
        InstallOutcome Outcome(InstallStatus status, string detail) => new(package.Id, package.WingetId, status, detail);

        if (!package.Uninstallable || package.Source == AppSource.Manual)
        {
            return Outcome(InstallStatus.Failed, "Mesura doesn't uninstall this app; remove it in Windows' Settings, Installed apps.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Outcome(InstallStatus.Cancelled, "Cancelled before this app.");
        }

        if (!wingetAvailable)
        {
            return Outcome(InstallStatus.WingetUnavailable, _winget.Refusal is { Length: > 0 } refusal ? refusal : "winget (App Installer) is not available on this machine.");
        }

        onProgress?.Invoke(package, $"Uninstalling {package.Name} ({package.WingetId})");
        try
        {
            var run = _winget.Uninstall(package, line =>
            {
                if (!WingetOutput.IsNoise(line))
                {
                    onProgress?.Invoke(package, line);
                }
            }, cancellationToken);

            if (!run.Launched)
            {
                return Outcome(InstallStatus.Failed, run.Refusal.Length > 0 ? run.Refusal : "winget could not be launched for this package.");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Outcome(InstallStatus.Cancelled, "Cancelled during the uninstall; winget was stopped.");
            }

            var (status, detail) = WingetOutput.DescribeUninstall(run.ExitCode);
            if (status is not (InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired))
            {
                return Outcome(status, detail);
            }

            return WingetOutput.DetectState(_winget.List(package), package.WingetId) switch
            {
                InstallState.Installed => Outcome(InstallStatus.Failed,
                    $"winget finished without an error, but {package.Name} is still installed; close it and try again, or remove it in Windows' Settings. ({WingetOutput.FormatExitCode(run.ExitCode)})"),
                InstallState.Unknown => Outcome(InstallStatus.NotConfirmed,
                    $"winget finished without an error ({WingetOutput.FormatExitCode(run.ExitCode)}), but whether {package.Name} is gone couldn't be checked, so the removal isn't confirmed."),
                _ => Outcome(status, detail),
            };
        }
        catch (OperationCanceledException)
        {
            return Outcome(InstallStatus.Cancelled, "Cancelled during the uninstall; winget was stopped.");
        }
        catch (Exception e)
        {
            return Outcome(InstallStatus.Failed, $"{e.GetType().Name}: {e.Message}");
        }
    }

    private InstallOutcome UpgradeOne(AppPackage package, bool wingetAvailable, Action<AppPackage, string>? onProgress, CancellationToken cancellationToken)
    {
        InstallOutcome Outcome(InstallStatus status, string detail) => new(package.Id, package.WingetId, status, detail);

        if (!package.Upgradable || package.Source == AppSource.Manual)
        {
            return Outcome(InstallStatus.Failed, "Mesura doesn't update this app; it keeps itself up to date or must be updated by hand.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Outcome(InstallStatus.Cancelled, "Cancelled before this app.");
        }

        if (!wingetAvailable)
        {
            return Outcome(InstallStatus.WingetUnavailable, _winget.Refusal is { Length: > 0 } refusal ? refusal : "winget (App Installer) is not available on this machine.");
        }

        if (BlockedHere(package))
        {
            return Outcome(InstallStatus.Blocked, BlockedDetail(package));
        }

        onProgress?.Invoke(package, $"Updating {package.Name} ({package.WingetId})");
        try
        {
            var before = CheckUpdate(package);
            var run = _winget.Upgrade(package, line =>
            {
                if (!WingetOutput.IsNoise(line))
                {
                    onProgress?.Invoke(package, line);
                }
            }, cancellationToken);

            if (!run.Launched)
            {
                return Outcome(InstallStatus.Failed, run.Refusal.Length > 0 ? run.Refusal : "winget could not be launched for this package.");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Outcome(InstallStatus.Cancelled, "Cancelled during the update; winget was stopped.");
            }

            var (status, detail) = WingetOutput.DescribeUpgrade(run.ExitCode);
            if (status is not (InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired))
            {
                return Outcome(status, detail);
            }

            var after = CheckUpdate(package);
            if (after.State == UpdateState.Available)
            {
                return Outcome(InstallStatus.Failed,
                    $"winget finished without an error, but still offers {after.AvailableVersion ?? "a newer version"}; close the app or restart Windows, then try again. ({WingetOutput.FormatExitCode(run.ExitCode)})");
            }

            var versions = before.InstalledVersion is { } from && before.AvailableVersion is { } to ? $" {from} to {to}" : "";
            if (after.State == UpdateState.Unknown)
            {
                // Product quality Phase 1 (MQ-05): an update that can't be read back is not reported as done.
                return Outcome(InstallStatus.NotConfirmed,
                    $"winget finished without an error ({WingetOutput.FormatExitCode(run.ExitCode)}), but whether {package.Name} was updated{versions} couldn't be checked, so the update isn't confirmed.");
            }

            return Outcome(status, status == InstallStatus.Succeeded ? $"Updated{versions}." : $"{detail}{versions}");
        }
        catch (OperationCanceledException)
        {
            return Outcome(InstallStatus.Cancelled, "Cancelled during the update; winget was stopped.");
        }
        catch (Exception e)
        {
            return Outcome(InstallStatus.Failed, $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Installs each package in plan order. Already-installed packages are reported and skipped when
    /// <paramref name="skipInstalled"/> is set; manual entries are reported, never run. The
    /// <paramref name="onProgress"/> callback receives each package before it starts and each meaningful output line.
    /// Cancellation stops before the next package and signals the running one to stop.
    /// </summary>
    public IReadOnlyList<InstallOutcome> Install(
        IReadOnlyList<AppPlanItem> plan,
        bool skipInstalled,
        Action<AppPackage, string>? onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var wingetAvailable = !plan.Any(i => i.Package.Source != AppSource.Manual) || _winget.IsAvailable();
        var outcomes = new List<InstallOutcome>();
        foreach (var item in plan)
        {
            outcomes.Add(InstallOne(item, skipInstalled, wingetAvailable, onProgress, cancellationToken));
        }

        return outcomes;
    }

    /// <summary>
    /// The waits before the app is looked for again when winget reported success but the app isn't found yet (installers that hand off to a background process,
    /// or register a moment after they exit). Tests set none.
    /// </summary>
    public IReadOnlyList<TimeSpan> RecheckDelays { get; set; } = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7)];

    /// <summary>
    /// After winget reported an install as done, looks for the app the way the Apps page does: its own detector, or <c>winget list --exact --id</c> (the exact
    /// package id, which winget correlates with Windows' list of installed programs for both the machine and the signed-in user, and with packaged apps; never a
    /// name match). Found: the install is done. Not found after the waits, or not checkable: <see cref="InstallStatus.NotConfirmed"/>, never "installed"
    /// (product quality, Phase 1, MQ-05).
    /// </summary>
    private InstallOutcome ConfirmInstalled(AppPackage package, InstallStatus status, string detail, int exitCode, CancellationToken cancellationToken)
    {
        InstallOutcome Outcome(InstallStatus s, string d) => new(package.Id, package.WingetId, s, d);
        var code = WingetOutput.FormatExitCode(exitCode);
        var restart = status == InstallStatus.SucceededRebootRequired ? " winget says Windows must restart to finish it." : "";
        if (!CanDetect(package))
        {
            return Outcome(InstallStatus.NotConfirmed,
                $"winget finished without an error ({code}), but Mesura has no way to see whether {package.Name} is installed, so the install isn't confirmed.{restart}");
        }

        var state = InstallState.Unknown;
        var why = "";
        for (var attempt = 0; ; attempt++)
        {
            (state, why) = LookFor(package);
            if (state == InstallState.Installed || attempt >= RecheckDelays.Count || cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (cancellationToken.WaitHandle.WaitOne(RecheckDelays[attempt]))
            {
                break; // cancelled while waiting: what is known now is reported
            }
        }

        return state switch
        {
            InstallState.Installed => Outcome(status, status == InstallStatus.Succeeded ? "Installed; found installed afterwards." : $"{detail} Found installed afterwards."),
            InstallState.NotInstalled => Outcome(InstallStatus.NotConfirmed,
                $"winget finished without an error ({code}), but {package.Name} isn't found installed afterwards. Some installers finish in the background: look at Apps again in a minute.{restart}"),
            _ => Outcome(InstallStatus.NotConfirmed,
                $"winget finished without an error ({code}), but whether {package.Name} is installed couldn't be checked{(why.Length > 0 ? $" ({why})" : "")}.{restart}"),
        };
    }

    /// <summary>The app's state now, read as <see cref="BuildPlan"/> reads it, with why it couldn't be read.</summary>
    private (InstallState State, string Why) LookFor(AppPackage package)
    {
        try
        {
            if (HasDetector(package))
            {
                var found = Detect(package);
                return (found.State, found.Technical);
            }

            var (state, _, technical) = WingetOutput.Diagnose(_winget.List(package), package.WingetId);
            return (state, technical);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return (InstallState.Unknown, e.Message);
        }
    }

    private InstallOutcome InstallOne(
        AppPlanItem item,
        bool skipInstalled,
        bool wingetAvailable,
        Action<AppPackage, string>? onProgress,
        CancellationToken cancellationToken)
    {
        var package = item.Package;
        if (package.InstallLocation && InstallFolderFor?.Invoke(package) is { Length: > 0 } folder)
        {
            package = package with { InstallFolder = folder };
        }

        InstallOutcome Outcome(InstallStatus status, string detail) => new(package.Id, package.WingetId, status, detail);

        if (package.Source == AppSource.Manual)
        {
            if (skipInstalled && item.State == InstallState.Installed)
            {
                return Outcome(InstallStatus.AlreadyInstalled, "Already installed; skipped."); // its own detector found it: nothing is left to the user
            }

            return Outcome(InstallStatus.Manual, package.Withdrawn.Length > 0 ? package.Withdrawn : $"Install by hand from {package.Url}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Outcome(InstallStatus.Cancelled, "Cancelled before this app.");
        }

        if (skipInstalled && item.State == InstallState.Installed)
        {
            return Outcome(InstallStatus.AlreadyInstalled, "Already installed; skipped.");
        }

        if (!wingetAvailable)
        {
            return Outcome(InstallStatus.WingetUnavailable, _winget.Refusal is { Length: > 0 } refusal ? refusal : "winget (App Installer) is not available on this machine.");
        }

        if (BlockedHere(package))
        {
            return Outcome(InstallStatus.Blocked, BlockedDetail(package));
        }

        onProgress?.Invoke(package, $"Installing {package.Name} ({package.WingetId})");
        try
        {
            var run = _winget.Install(package, line =>
            {
                if (!WingetOutput.IsNoise(line))
                {
                    onProgress?.Invoke(package, line);
                }
            }, cancellationToken);

            if (!run.Launched)
            {
                return Outcome(InstallStatus.Failed, run.Refusal.Length > 0 ? run.Refusal : "winget could not be launched for this package.");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return Outcome(InstallStatus.Cancelled, "Cancelled during install; winget was stopped.");
            }

            var (status, detail) = WingetOutput.DescribeInstall(run.ExitCode);
            return status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired
                ? ConfirmInstalled(package, status, detail, run.ExitCode, cancellationToken)
                : Outcome(status, detail);
        }
        catch (OperationCanceledException)
        {
            return Outcome(InstallStatus.Cancelled, "Cancelled during install; winget was stopped.");
        }
        catch (Exception e)
        {
            // One package's failure must not break the batch.
            return Outcome(InstallStatus.Failed, $"{e.GetType().Name}: {e.Message}");
        }
    }
}
