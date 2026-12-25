using Mesura.Core.Apps;

namespace Mesura.Core.Tests.Apps;

/// <summary>
/// Product quality Phase 1 (MQ-05): winget's exit code is not an install. After a success code the app is looked for the way the Apps page looks for it (its
/// own detector, or <c>winget list --exact --id</c>, which covers machine-wide and per-user installs and packaged apps); found is installed, anything else is
/// "not confirmed", never "installed".
/// </summary>
public sealed class InstallVerificationTests
{
    private static readonly AppPackage Brave = AppCatalog.Default.ById("brave")!;
    // An app winget can install but not list and that has no detector, as Vencord was in the catalog until 2026-12-23.
    private static readonly AppPackage Vencord = AppCatalog.Default.ById("vencord")! with { Source = AppSource.Winget, Url = "", Detectable = false };
    private static readonly AppPackage Notepad = AppCatalog.Default.ById("notepadpp")!; // one Mesura uninstalls and updates

    /// <summary>
    /// The PC as winget sees it: what is installed, whether an install registers (an installer that hands off to a background process and returns early never
    /// does in time), after how many looks it shows (a registration that lags the installer's exit), and whether a look afterwards can be made at all.
    /// </summary>
    private sealed class Pc(params string[] installed) : IWingetRunner
    {
        private readonly HashSet<string> _installed = new(installed, StringComparer.OrdinalIgnoreCase);
        private int _hiddenFor;
        private bool _installedOnce;

        public int Exit { get; set; }
        public bool Registers { get; set; } = true;
        public int ShowsAfterLooks { get; set; }
        public bool LookFails { get; set; }
        public int Looks { get; private set; }
        public Action? OnLook { get; set; }

        public bool IsAvailable() => true;

        public WingetRunResult List(AppPackage package)
        {
            OnLook?.Invoke();
            if (_installedOnce)
            {
                Looks++;
            }

            if (_installedOnce && LookFails)
            {
                return new WingetRunResult(true, unchecked((int)0x8A150107), "");
            }

            if (_hiddenFor > 0)
            {
                _hiddenFor--;
                return new WingetRunResult(true, WingetOutput.NoApplicationsFound, "No installed package found matching input criteria.");
            }

            return _installed.Contains(package.WingetId)
                ? new WingetRunResult(true, 0, $"Name Id Version Source\n------\n{package.Name} {package.WingetId} 1.0 winget")
                : new WingetRunResult(true, WingetOutput.NoApplicationsFound, "No installed package found matching input criteria.");
        }

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            _installedOnce = true;
            if (Registers && WingetOutput.DescribeInstall(Exit).Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired)
            {
                _installed.Add(package.WingetId);
                _hiddenFor = ShowsAfterLooks;
            }

            return new WingetRunResult(true, Exit);
        }
    }

    private static InstallOutcome InstallOne(IWingetRunner winget, AppPackage package, IReadOnlyList<TimeSpan>? waits = null,
        IReadOnlyDictionary<string, Func<InstallState>>? detectors = null, CancellationTokenSource? cancel = null) =>
        Assert.Single(new AppInstallService(winget, detectors) { RecheckDelays = waits ?? [] }
            .Install([new AppPlanItem(package, InstallState.NotInstalled)], skipInstalled: true, null, cancel?.Token ?? TestContext.Current.CancellationToken));

    [Fact]
    public void Exit_zero_with_the_app_found_afterwards_is_installed()
    {
        var outcome = InstallOne(new Pc(), Brave);

        Assert.Equal(InstallStatus.Succeeded, outcome.Status);
        Assert.Contains("found installed afterwards", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Exit_zero_without_the_app_found_afterwards_is_not_confirmed_never_installed()
    {
        var outcome = InstallOne(new Pc { Registers = false }, Brave);

        Assert.Equal(InstallStatus.NotConfirmed, outcome.Status);
        Assert.False(outcome.Ok);
        Assert.Contains("isn't found installed afterwards", outcome.Detail, StringComparison.Ordinal);
        Assert.Contains("0x00000000", outcome.Detail, StringComparison.Ordinal); // winget's own code stays in the detail
    }

    [Fact]
    public void An_installer_that_registers_a_moment_after_it_exits_is_found_on_a_later_look()
    {
        var pc = new Pc { ShowsAfterLooks = 2 };

        var outcome = InstallOne(pc, Brave, waits: [TimeSpan.Zero, TimeSpan.Zero]);

        Assert.Equal(InstallStatus.Succeeded, outcome.Status);
        Assert.Equal(3, pc.Looks);
    }

    [Fact]
    public void An_installer_that_registers_later_than_every_look_is_not_confirmed_and_says_to_look_again()
    {
        var pc = new Pc { ShowsAfterLooks = 5 };

        var outcome = InstallOne(pc, Brave, waits: [TimeSpan.Zero, TimeSpan.Zero]);

        Assert.Equal(InstallStatus.NotConfirmed, outcome.Status);
        Assert.Equal(3, pc.Looks); // the first look and one after each wait, no more
        Assert.Contains("look at Apps again", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_look_afterwards_that_fails_is_not_confirmed_with_the_reason()
    {
        var outcome = InstallOne(new Pc { LookFails = true }, Brave);

        Assert.Equal(InstallStatus.NotConfirmed, outcome.Status);
        Assert.Contains("couldn't be checked", outcome.Detail, StringComparison.Ordinal);
        Assert.Contains("0x8A150107", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_install_is_failed_and_is_not_looked_for()
    {
        var pc = new Pc { Exit = unchecked((int)0x8A150101) };

        var outcome = InstallOne(pc, Brave);

        Assert.Equal(InstallStatus.Failed, outcome.Status);
        Assert.Equal(0, pc.Looks);
    }

    [Fact]
    public void A_restart_required_install_found_afterwards_keeps_its_restart()
    {
        var outcome = InstallOne(new Pc { Exit = unchecked((int)0x8A150109) }, Brave);

        Assert.Equal(InstallStatus.SucceededRebootRequired, outcome.Status);
    }

    [Fact]
    public void A_restart_required_install_not_found_afterwards_is_not_confirmed_and_still_mentions_the_restart()
    {
        var outcome = InstallOne(new Pc { Exit = unchecked((int)0x8A150109), Registers = false }, Brave);

        Assert.Equal(InstallStatus.NotConfirmed, outcome.Status);
        Assert.Contains("restart", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_mesura_cannot_see_is_not_confirmed_because_nothing_can_confirm_it()
    {
        var outcome = InstallOne(new Pc(), Vencord); // no detector given, and winget can't list it

        Assert.Equal(InstallStatus.NotConfirmed, outcome.Status);
        Assert.Contains("no way to see", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_with_its_own_detector_is_confirmed_by_that_detector_not_by_winget()
    {
        var installed = false;
        var detectors = new Dictionary<string, Func<InstallState>> { ["vencord"] = () => installed ? InstallState.Installed : InstallState.NotInstalled };
        var pc = new Pc { OnLook = () => installed = true }; // nothing else marks it installed

        var notThere = InstallOne(new Pc(), Vencord, detectors: detectors);
        Assert.Equal(InstallStatus.NotConfirmed, notThere.Status);

        installed = true;
        var there = InstallOne(pc, Vencord, detectors: detectors);
        Assert.Equal(InstallStatus.Succeeded, there.Status);
    }

    [Fact]
    public void Cancelling_while_waiting_to_look_again_ends_the_wait_and_reports_what_is_known()
    {
        using var cancel = new CancellationTokenSource();
        var pc = new Pc { Registers = false };
        cancel.CancelAfter(TimeSpan.FromMilliseconds(300)); // the user cancels while Mesura waits an hour to look again
        var started = DateTime.UtcNow;

        var outcome = InstallOne(pc, Brave, waits: [TimeSpan.FromHours(1)], cancel: cancel);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromMinutes(1)); // the hour's wait was not waited
        Assert.NotEqual(InstallStatus.Succeeded, outcome.Status);
    }

    [Fact]
    public void An_uninstall_and_an_update_that_cannot_be_read_back_are_not_confirmed()
    {
        var removal = Assert.Single(new AppInstallService(new UnreadableAfter("Notepad++.Notepad++")).Uninstall([Notepad], null, TestContext.Current.CancellationToken));
        Assert.Equal(InstallStatus.NotConfirmed, removal.Status);
        Assert.Contains("isn't confirmed", removal.Detail, StringComparison.Ordinal);

        var update = Assert.Single(new AppInstallService(new UnreadableAfter("Notepad++.Notepad++")).Upgrade([Notepad], null, TestContext.Current.CancellationToken));
        Assert.Equal(InstallStatus.NotConfirmed, update.Status); // winget can't say afterwards whether an update is still offered
        Assert.Contains("isn't confirmed", update.Detail, StringComparison.Ordinal);
    }

    /// <summary>winget runs the change and exits 0; afterwards nothing can be read.</summary>
    private sealed class UnreadableAfter(string id) : IWingetRunner
    {
        private bool _ran;

        public bool IsAvailable() => true;

        public WingetRunResult List(AppPackage package) => _ran
            ? new WingetRunResult(true, unchecked((int)0x8A150107), "")
            : new WingetRunResult(true, 0, $"Name Id\n---\n{package.Name} {id} 1.0 winget");

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => WingetRunResult.NotLaunched;

        public WingetRunResult Uninstall(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            _ran = true;
            return new WingetRunResult(true, 0);
        }

        public WingetRunResult Upgrade(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            _ran = true;
            return new WingetRunResult(true, 0);
        }
    }
}
