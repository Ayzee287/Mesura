using Mesura.Core.Apps;

namespace Mesura.Core.Tests.Apps;

/// <summary>
/// Product quality MQ-03: Spotify's winget manifest says <c>ElevationRequirement: elevationProhibited</c>, and winget refuses it with <c>0x8A150056</c> wherever the
/// installer would get an administrator token. On a PC where every program the user starts has one (User Account Control off, or the built-in Administrator
/// unfiltered) Mesura now says so before anything runs, instead of starting winget to fail. Whether the token is elevated comes from the runner; here it is a stand-in.
/// </summary>
public sealed class ElevationProhibitedTests
{
    private sealed class Pc(bool? installerSeesAdministrator) : IWingetRunner
    {
        public List<string> Calls { get; } = [];

        public bool IsAvailable() => true;

        public WingetRunResult List(AppPackage package)
        {
            Calls.Add("list " + package.WingetId);
            return new WingetRunResult(true, WingetOutput.NoApplicationsFound, "No installed package found matching input criteria.");
        }

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            Calls.Add("install " + package.WingetId);
            return new WingetRunResult(true, 0);
        }

        public bool? InstallerSeesAdministrator(AppPackage package) => installerSeesAdministrator;
    }

    private static readonly AppPackage Spotify = AppCatalog.Default.ById("spotify")!;

    private static InstallOutcome InstallOne(Pc pc, AppPackage package) =>
        Assert.Single(new AppInstallService(pc) { RecheckDelays = [] }
            .Install([new AppPlanItem(package, InstallState.NotInstalled)], skipInstalled: true, null, TestContext.Current.CancellationToken));

    [Fact]
    public void Spotify_is_marked_as_refusing_administrator_rights_and_nothing_else_is()
    {
        Assert.True(Spotify.ElevationProhibited);
        Assert.Equal(["spotify"], AppCatalog.Default.Packages.Where(p => p.ElevationProhibited).Select(p => p.Id));
    }

    [Fact]
    public void Where_the_installer_would_get_an_administrator_token_nothing_is_started_and_the_reason_is_said()
    {
        var pc = new Pc(installerSeesAdministrator: true);

        var outcome = InstallOne(pc, Spotify);

        Assert.Equal(InstallStatus.Blocked, outcome.Status); // D-106: not started on purpose, installed by hand; not a failure
        Assert.DoesNotContain(pc.Calls, c => c.StartsWith("install", StringComparison.Ordinal));
        Assert.Contains(AppInstallService.ElevatedEverywhere, outcome.Detail, StringComparison.Ordinal);
        Assert.Contains("0x8A150056", outcome.Detail, StringComparison.Ordinal);
        Assert.True(new AppInstallService(pc).BlockedHere(Spotify));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)] // unknown: winget's own answer stands, nothing is refused on a guess
    public void With_a_normal_token_or_when_it_cant_be_told_the_install_runs(bool? elevated)
    {
        var pc = new Pc(elevated);

        InstallOne(pc, Spotify);

        Assert.Contains("install Spotify.Spotify", pc.Calls);
        Assert.False(new AppInstallService(pc).BlockedHere(Spotify));
    }

    [Fact]
    public void An_app_without_the_mark_is_never_blocked_by_an_administrator_token()
    {
        var pc = new Pc(installerSeesAdministrator: true);
        var sevenZip = AppCatalog.Default.ById("sevenzip")!;

        InstallOne(pc, sevenZip);

        Assert.Contains("install " + sevenZip.WingetId, pc.Calls);
    }
}
