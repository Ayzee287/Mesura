using Mesura.Core.Apps;
using Mesura.Core.Setup;

namespace Mesura.Core.Tests.Apps;

/// <summary>
/// Owner's decision, 2026-12-23: winget's Vencord package became a portable one (1.5.2, 2026-11-26), so winget copies the installer and never runs it, and Discord stays
/// unpatched. The entry stays in the catalog, listed and with its own detector, and the user installs Vencord manually from its own page; Mesura starts nothing for it.
/// </summary>
public sealed class VencordByHandTests
{
    private const string Page = "https://vencord.dev/download/";
    private static readonly AppPackage Vencord = AppCatalog.Default.ById("vencord")!;

    /// <summary>A winget that records every call; nothing is installed.</summary>
    private sealed class Recorder : IWingetRunner
    {
        public List<string> Calls { get; } = [];

        public bool IsAvailable() => true;

        public WingetRunResult List(AppPackage package)
        {
            Calls.Add("list");
            return new WingetRunResult(true, WingetOutput.NoApplicationsFound);
        }

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            Calls.Add("install");
            return new WingetRunResult(true, 0);
        }
    }

    private static AppInstallService Service(Recorder winget, InstallState patched) =>
        new(winget, new Dictionary<string, Func<InstallState>> { ["vencord"] = () => patched }) { RecheckDelays = [] };

    private static InstallOutcome Install(Recorder winget, InstallState patched, bool skipInstalled = true)
    {
        var service = Service(winget, patched);
        return Assert.Single(service.Install(service.BuildPlan([Vencord]), skipInstalled, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Vencord_stays_listed_and_points_at_its_own_download_page()
    {
        Assert.Equal(AppSource.Manual, Vencord.Source);
        Assert.Equal(Page, Vencord.Url);
        Assert.True(Vencord.Listed);
        Assert.Equal("", Vencord.Withdrawn);
        Assert.Equal("Vendicated.Vencord", Vencord.WingetId); // kept, so its history still reads as the same app
        Assert.Contains("vencord", AppCatalog.Default.BundleById("everyday")!.AppIds);
    }

    [Theory]
    [InlineData(InstallState.NotInstalled)]
    [InlineData(InstallState.Unknown)]
    public void Installing_it_runs_nothing_and_names_the_page(InstallState patched)
    {
        var winget = new Recorder();

        var outcome = Install(winget, patched);

        Assert.Equal(InstallStatus.Manual, outcome.Status);
        Assert.Contains(Page, outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(winget.Calls);
    }

    [Fact]
    public void A_patched_discord_is_already_installed_not_something_left_to_do()
    {
        var winget = new Recorder();

        Assert.Equal(InstallStatus.AlreadyInstalled, Install(winget, InstallState.Installed).Status);
        Assert.Equal(InstallStatus.Manual, Install(winget, InstallState.Installed, skipInstalled: false).Status); // asked to install it again: still by hand
        Assert.Empty(winget.Calls);
    }

    [Fact]
    public void A_saved_profile_that_names_vencord_still_loads()
    {
        var profile = SetupProfile.Parse("""
            { "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "saved with 1.0", "description": "", "apps": [ "discord", "vencord" ] }
            """, AppCatalog.Default);

        Assert.Equal(["discord", "vencord"], profile.ResolveApps(AppCatalog.Default).Select(p => p.Id));
    }
}
