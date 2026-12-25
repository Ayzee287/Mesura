using Mesura.Core.Apps;
using Mesura.Core.Setup;

namespace Mesura.Core.Tests.Setup;

public sealed class SetupProfileTests
{
    private static string Profile(string body) =>
        "{ \"kind\": \"Mesura.SetupProfile\", \"schemaVersion\": 1, \"name\": \"P\", " + body + " }";

    [Fact]
    public void Resolves_bundles_then_apps_once_each_and_filters_config_ports()
    {
        var profile = SetupProfile.Parse(Profile("""
            "bundles": ["everyday"], "apps": ["brave", "steam"],
            "configBundle": "my-config.json", "configApps": ["brave", "STEAM"]
            """), AppCatalog.Default);

        var apps = profile.ResolveApps(AppCatalog.Default).Select(p => p.Id).ToList();
        Assert.Equal(["brave", "discord", "vencord", "spotify", "sevenzip", "steam"], apps);
        Assert.Equal(["steam", "brave"], profile.ResolveConfigPorts().Select(p => p.Id));
    }

    [Fact]
    public void Comments_and_trailing_commas_are_accepted_in_a_hand_edited_profile()
    {
        var profile = SetupProfile.Parse("""
            {
              // my PC
              "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "P",
              "apps": [ "brave", ],
            }
            """, AppCatalog.Default);

        Assert.Equal(["brave"], profile.Apps);
        Assert.Empty(profile.ResolveConfigPorts()); // no bundle, no config step
    }

    [Fact]
    public void A_profile_naming_an_operation_the_catalog_has_since_made_guided_still_loads()
    {
        // Saved by the 0.1.0 build, when the Widgets button was still written (it is guided since the 2026-10-22 audit).
        var profile = SetupProfile.Parse(Profile("\"windows\": [\"explorer.show-extensions\", \"security.firewall-status\"]"), AppCatalog.Default);

        Assert.Equal(["explorer.show-extensions", "security.firewall-status"], profile.Windows);
    }

    [Theory]
    [InlineData("\"apps\": [\"nope\"]", "'nope'")]
    [InlineData("\"bundles\": [\"nope\"]", "'nope'")]
    [InlineData("\"configBundle\": \"x.json\", \"configApps\": [\"chrome\"]", "'chrome'")]
    [InlineData("\"configBundle\": \"C:\\\\Users\\\\me\\\\x.json\"", "relative")]
    [InlineData("\"description\": \"empty\"", "selects nothing: give it 'apps', 'bundles', a 'configBundle', 'levels', 'windows', 'removedApps' or 'nvidia'.")]
    public void Invalid_profiles_are_rejected_with_a_pointed_message(string body, string expected)
    {
        var e = Assert.Throws<FormatException>(() => SetupProfile.Parse(Profile(body), AppCatalog.Default));
        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_profile_saved_from_a_machine_keeps_installed_apps_and_applied_operations_and_reads_back()
    {
        var catalog = AppCatalog.Default;
        var windows = Mesura.Core.Windows.WindowsCatalog.Default;
        var apps = new[]
        {
            new AppPlanItem(catalog.ById("brave")!, InstallState.Installed),
            new AppPlanItem(catalog.ById("steam")!, InstallState.NotInstalled),
            new AppPlanItem(catalog.ById("vencord")!, InstallState.Unknown),
        };
        var applied = windows.ById("explorer.show-extensions")!;
        var pending = windows.ById("start.no-recommendations")!;
        var partial = windows.ById("notifications.no-tips-and-suggestions")!;
        var guided = windows.Operations.First(o => !o.Applicable);
        Mesura.Core.Windows.OperationEvaluation Eval(Mesura.Core.Windows.WindowsOperation op, Mesura.Core.Windows.OperationState state) => new(op, state, "", []);

        var profile = SetupProfile.FromMachine("my-setup", "Saved.", apps,
            [Eval(applied, Mesura.Core.Windows.OperationState.Applied), Eval(pending, Mesura.Core.Windows.OperationState.NotApplied),
             Eval(partial, Mesura.Core.Windows.OperationState.Partial), Eval(guided, Mesura.Core.Windows.OperationState.Applied)],
            "my-setup.settings.json");

        Assert.Equal(["brave"], profile.Apps); // not installed and undetectable apps are left out
        Assert.Equal(["explorer.show-extensions"], profile.Windows); // only fully applied, applicable operations
        var back = SetupProfile.Parse(profile.ToJson(), catalog, windows);
        Assert.Equal(profile.Name, back.Name);
        Assert.Equal(profile.Description, back.Description);
        Assert.Equal(profile.Apps, back.Apps);
        Assert.Equal(profile.Windows, back.Windows);
        Assert.Equal("my-setup.settings.json", back.ConfigBundle);
        Assert.DoesNotContain("bundles", profile.ToJson(), StringComparison.Ordinal); // empty lists aren't written
    }

    [Fact]
    public void A_saved_setup_never_carries_what_only_happens_to_be_so_on_this_PC()
    {
        // Found by the round trip through two Windows (2026-12-24): apps that were never on the first PC, a service and a feature Windows already ships that way, and plan values were all saved
        // as "applied", so restoring the setup would have removed apps from the second PC that nobody had chosen to remove.
        var windows = Mesura.Core.Windows.WindowsCatalog.Default;
        string[] byChance = ["apps.remove-photos", "services.print-on", "features.recall-off", "network.tcp-heuristics-off", "cpu.core-parking-off", "power.balanced"];
        var state = byChance.Append("explorer.show-extensions")
            .Select(id => new Mesura.Core.Windows.OperationEvaluation(windows.ById(id)!, Mesura.Core.Windows.OperationState.Applied, "", [])).ToList();

        Assert.Equal(["explorer.show-extensions"], SetupProfile.FromMachine("pc", "", [], state, null).Windows);
        // Chosen here, a service or a feature is carried. Removing an app never is, as a setting: which apps went is a list of its own (AppRemoval).
        var chosen = SetupProfile.FromMachine("pc", "", [], state, null, chosenHere: new HashSet<string> { "services.print-on", "explorer.show-extensions", "apps.remove-photos" }, removedApps: ["Microsoft.Windows.Photos"]);
        Assert.Equal(["explorer.show-extensions", "services.print-on"], chosen.Windows.Order(StringComparer.Ordinal));
        Assert.Equal(["Microsoft.Windows.Photos"], chosen.RemovedApps);
    }

    [Fact]
    public void A_registry_value_nobody_set_with_Mesura_is_named_and_not_saved_as_a_choice()
    {
        // An untouched Windows already has the advertising ID off or its own processor priority value, depending on how it was installed (seen in Windows Sandbox, 2026-12-24).
        var windows = Mesura.Core.Windows.WindowsCatalog.Default;
        var state = new[] { "privacy.no-advertising-id", "cpu.win32-priority-separation-default", "explorer.show-extensions", "services.print-on", "apps.remove-photos" }
            .Select(id => new Mesura.Core.Windows.OperationEvaluation(windows.ById(id)!, Mesura.Core.Windows.OperationState.Applied, "", [])).ToList();
        var chosen = new HashSet<string> { "explorer.show-extensions" };

        Assert.Equal(["explorer.show-extensions"], SetupProfile.FromMachine("pc", "", [], state, null, chosenHere: chosen).Windows);
        Assert.Equal(["privacy.no-advertising-id", "cpu.win32-priority-separation-default"], SetupProfile.NotChosen(state, null, chosen).Select(o => o.Id)); // not services, features and apps: half a Windows
        Assert.Empty(SetupProfile.FromMachine("pc", "", [], state, null, chosenHere: new HashSet<string>()).Windows);
    }

    [Fact]
    public void A_setting_waiting_for_a_restart_or_a_sign_out_is_saved_too()
    {
        // Found by the same round trip: a setup is often saved right after it was made and before Windows restarts, and what still waited for that was left out without a word.
        var windows = Mesura.Core.Windows.WindowsCatalog.Default;
        var waiting = new Mesura.Core.Windows.OperationEvaluation(windows.ById("input.accessibility-shortcuts-off")!, Mesura.Core.Windows.OperationState.PendingRestart, "", []);

        Assert.Equal(["input.accessibility-shortcuts-off"], SetupProfile.FromMachine("pc", "", [], [waiting], null).Windows);
    }

    [Fact]
    public void A_saved_setup_says_which_Mesura_wrote_it_and_older_files_without_it_still_open()
    {
        var profile = SetupProfile.FromMachine("pc", "", [new AppPlanItem(AppCatalog.Default.ById("brave")!, InstallState.Installed)], [], null) with { SavedWith = "1.1.0" };
        Assert.Equal("1.1.0", SetupProfile.Parse(profile.ToJson(), AppCatalog.Default).SavedWith);
        Assert.Null(SetupProfile.Parse(Profile("\"apps\": [\"brave\"]"), AppCatalog.Default).SavedWith);
        Assert.DoesNotContain("savedWith", (profile with { SavedWith = null }).ToJson(), StringComparison.Ordinal);
        Assert.Null(SetupProfile.Parse(Profile("\"apps\": [\"brave\"], \"savedWith\": \"<b>not a version</b>\""), AppCatalog.Default).SavedWith);
    }

    [Fact]
    public void A_machine_with_nothing_to_carry_gives_a_profile_that_selects_nothing()
    {
        var profile = SetupProfile.FromMachine("empty", "", [], [], configBundle: null);
        Assert.False(profile.SelectsAnything);
    }

    [Fact]
    public void A_run_is_ok_only_when_every_step_ended_well()
    {
        var ok = SetupRun.Create("id", "apps-install", null, "a", "b",
            [new InstallOutcome("x", "X.X", InstallStatus.AlreadyInstalled, ""), new InstallOutcome("y", "", InstallStatus.Manual, "")], []);
        var failed = SetupRun.Create("id", "apps-install", null, "a", "b",
            [new InstallOutcome("x", "X.X", InstallStatus.Failed, "")], []);
        var skipped = SetupRun.Create("id", "config-import", null, "a", "b", [],
            [new ConfigImportOutcome("brave", "Brave", ConfigImportStatus.SkippedAppRunning, [], [], [], [])]);

        Assert.True(ok.Ok);
        Assert.False(failed.Ok);
        Assert.False(skipped.Ok);
        Assert.Equal("20261018T090502Z-profile", SetupRun.NewId(new DateTimeOffset(2026, 10, 18, 11, 5, 2, TimeSpan.FromHours(2)), "profile"));
    }
}
