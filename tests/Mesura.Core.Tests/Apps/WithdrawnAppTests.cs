using Mesura.Core.Apps;
using Mesura.Core.Setup;

namespace Mesura.Core.Tests.Apps;

/// <summary>
/// Product quality, D-3 (owner, 2026-12-15; checked 2026-12-17): Medal's only winget package and winget's NVCleanstall package both point at installers
/// that answer 404. Medal leaves the installable catalog but stays in it, so saved profiles, bundles and history still name it; no replacement package id or
/// download is named for it. NVCleanstall is installed by hand from TechPowerUp, its maker. Nothing here runs winget for either.
/// </summary>
public sealed class WithdrawnAppTests
{
    private static readonly AppCatalog Catalog = AppCatalog.Default;

    /// <summary>A winget that records every call; nothing is installed.</summary>
    private sealed class Recorder : IWingetRunner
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
    }

    private static InstallOutcome InstallOne(Recorder winget, AppPackage package) =>
        Assert.Single(new AppInstallService(winget) { RecheckDelays = [] }
            .Install([new AppPlanItem(package, InstallState.NotInstalled)], skipInstalled: true, null, TestContext.Current.CancellationToken));

    [Fact]
    public void Medal_stays_in_the_catalog_but_is_withdrawn_not_listed_and_names_no_source()
    {
        var medal = Catalog.ById("medal")!;

        Assert.Equal(AppSource.Manual, medal.Source);
        Assert.False(medal.Listed);
        Assert.False(medal.Upgradable);
        Assert.False(medal.Uninstallable);
        Assert.Equal("", medal.Url); // no replacement download is named (owner)
        Assert.Equal("MedalB.V.Medal", medal.WingetId); // kept, so its history still reads as the same app
        Assert.Contains("no longer installs Medal", medal.Withdrawn, StringComparison.Ordinal);
    }

    [Fact]
    public void Installing_medal_runs_nothing_and_says_why()
    {
        var winget = new Recorder();

        var outcome = InstallOne(winget, Catalog.ById("medal")!);

        Assert.Equal(InstallStatus.Manual, outcome.Status);
        Assert.Contains("no longer installs Medal", outcome.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(winget.Calls, c => c.StartsWith("install", StringComparison.Ordinal));
    }

    [Fact]
    public void A_saved_profile_that_names_medal_still_loads_and_offers_it_as_by_hand()
    {
        var profile = SetupProfile.Parse("""
            { "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "saved with 1.0", "description": "", "apps": [ "brave", "medal" ] }
            """, Catalog);

        var medal = Assert.Single(profile.ResolveApps(Catalog), p => p.Id == "medal");
        Assert.Equal(AppSource.Manual, medal.Source);
    }

    [Fact]
    public void Nvcleanstall_is_installed_by_hand_from_techpowerup_and_never_through_winget()
    {
        var nvcleanstall = Catalog.ById("nvcleanstall")!;
        Assert.Equal(AppSource.Manual, nvcleanstall.Source);
        Assert.Equal("https://www.techpowerup.com/download/techpowerup-nvcleanstall/", nvcleanstall.Url);
        Assert.Equal("", nvcleanstall.Withdrawn); // not withdrawn: the NVIDIA driver step still uses it
        Assert.Contains("nvcleanstall", Catalog.BundleById("nvidia")!.AppIds);

        var winget = new Recorder();
        var outcome = InstallOne(winget, nvcleanstall);

        Assert.Equal(InstallStatus.Manual, outcome.Status);
        Assert.Contains("techpowerup.com/download/techpowerup-nvcleanstall", outcome.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(winget.Calls, c => c.StartsWith("install", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"listed\": true")]
    [InlineData("\"upgrade\": true")]
    [InlineData("\"uninstall\": true")]
    [InlineData("\"url\": \"https://example.invalid/\"")]
    public void A_withdrawn_entry_cannot_be_offered_again_by_another_field(string field)
    {
        var json = $$"""
            { "kind": "Mesura.AppCatalog", "schemaVersion": 2,
              "apps": [ { "id": "old", "wingetId": "Old.App", "name": "Old", "category": "Gaming", "withdrawn": "Gone.", {{field}} } ],
              "bundles": [] }
            """;

        var e = Assert.Throws<FormatException>(() => AppCatalog.Parse(json));
        Assert.Contains("Withdrawn app 'old'", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_manual_entry_still_needs_a_url_unless_it_is_withdrawn()
    {
        const string NoUrl = """
            { "kind": "Mesura.AppCatalog", "schemaVersion": 2, "apps": [ { "id": "x", "name": "X", "category": "Utility", "source": "manual" } ], "bundles": [] }
            """;
        Assert.Throws<FormatException>(() => AppCatalog.Parse(NoUrl));

        var withdrawn = AppCatalog.Parse("""
            { "kind": "Mesura.AppCatalog", "schemaVersion": 2, "apps": [ { "id": "x", "wingetId": "X.X", "name": "X", "category": "Utility", "withdrawn": "Gone." } ], "bundles": [] }
            """).ById("x")!;
        Assert.Equal(AppSource.Manual, withdrawn.Source);
        Assert.False(withdrawn.Listed);
        Assert.Equal("Gone.", withdrawn.Withdrawn);
    }
}
