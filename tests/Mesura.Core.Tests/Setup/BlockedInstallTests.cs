using Mesura.Core.Apps;
using Mesura.Core.Setup;

namespace Mesura.Core.Tests.Setup;

/// <summary>
/// D-106 (S0-07): an install Mesura deliberately didn't start (the installer refuses administrator rights and every program here gets them) is
/// <see cref="InstallStatus.Blocked"/>, something the user does by hand, not a failure; and S-09: a run whose apps are only installed by hand waits on the user,
/// it is not "succeeded". Records written before D-106 (such an install recorded as <see cref="InstallStatus.Failed"/>, "Nothing was started") read as they did.
/// </summary>
public sealed class BlockedInstallTests
{
    private const string BlockedDetail =
        "Spotify's installer refuses to run with administrator rights (winget 0x8A150056), and on this PC the programs you start run with them "
        + "(User Account Control is off, or this is the built-in Administrator account) " + AppInstallService.ElevatedEverywhere
        + ". Nothing was started. Install it from the vendor's site, or turn User Account Control on and sign in again.";

    private static SetupRun Run(params InstallOutcome[] apps) => SetupRun.Create("20261218T100000Z-apps-install", "apps-install", null, "a", "b", apps, []);

    // Step 1 of S0-07: how a history record keeps an install status, and what a build does with one it doesn't know (an older build reading a newer record).

    [Fact]
    public void A_history_record_keeps_the_install_status_by_name_and_reads_it_back()
    {
        var run = Run(new InstallOutcome("spotify", "Spotify.Spotify", InstallStatus.Blocked, BlockedDetail));

        var json = run.ToJson();
        var back = SetupRun.FromJson(json);

        Assert.Contains("\"status\": \"Blocked\"", json, StringComparison.Ordinal);
        Assert.Equal(InstallStatus.Blocked, Assert.Single(back.Apps).Status);
        Assert.Equal(BlockedDetail, back.Apps[0].Detail);
    }

    [Fact]
    public void A_record_with_an_install_status_this_build_doesnt_know_is_refused_as_unreadable_not_misread()
    {
        var json = Run(new InstallOutcome("spotify", "Spotify.Spotify", InstallStatus.Failed, "x")).ToJson()
            .Replace("\"status\": \"Failed\"", "\"status\": \"SomethingNewer\"", StringComparison.Ordinal);

        Assert.Throws<FormatException>(() => SetupRun.FromJson(json));
    }

    [Fact]
    public void The_new_status_is_added_after_the_existing_ones_so_their_numbers_dont_move()
    {
        Assert.Equal(8, (int)InstallStatus.Blocked);
        Assert.Equal(7, (int)InstallStatus.NotConfirmed);
        Assert.Equal(4, (int)InstallStatus.Failed);
    }

    // Step 2: the status matrix.

    [Fact]
    public void A_blocked_install_waits_on_the_user_it_is_not_a_problem_and_not_a_success()
    {
        var run = Run(new InstallOutcome("spotify", "Spotify.Spotify", InstallStatus.Blocked, BlockedDetail));

        var item = Assert.Single(RunFollowUp.For(run, _ => "Spotify"));
        Assert.Equal(FollowUpKind.ByHand, item.Kind);
        Assert.StartsWith("Spotify", item.Text, StringComparison.Ordinal);
        Assert.Contains("Nothing was started", item.Text, StringComparison.Ordinal);
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(run));
        Assert.False(run.Ok);
        Assert.False(run.ChangedNothing);
        Assert.False(new InstallOutcome("spotify", "Spotify.Spotify", InstallStatus.Blocked, "").Ok);
        Assert.Equal("by hand", StepWords.Install(InstallStatus.Blocked));
    }

    [Fact]
    public void A_blocked_install_beside_a_failed_one_still_needs_attention_and_beside_a_success_still_waits()
    {
        var blocked = new InstallOutcome("spotify", "Spotify.Spotify", InstallStatus.Blocked, BlockedDetail);

        Assert.Equal(RunStatus.NeedsAttention, RunFollowUp.Status(Run(blocked, new InstallOutcome("obs", "OBSProject.OBSStudio", InstallStatus.Failed, "exit 1"))));
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(Run(blocked, new InstallOutcome("brave", "Brave.Brave", InstallStatus.Succeeded, ""))));
    }

    // Step 3: S-09.

    [Fact]
    public void A_run_whose_apps_are_only_installed_by_hand_waits_on_the_user_instead_of_reading_as_done()
    {
        var run = Run(new InstallOutcome("nvcleanstall", "TechPowerUp.NVCleanstall", InstallStatus.Manual, "Install by hand from https://example.org/"));

        Assert.Equal(FollowUpKind.ByHand, Assert.Single(RunFollowUp.For(run, id => id)).Kind);
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(run));
        Assert.True(run.Ok); // a manual entry is manual by design: nothing ended badly
    }

    // Step 4: records written before D-106.

    [Fact]
    public void An_older_record_of_a_blocked_install_still_reads_as_a_failure_as_it_did()
    {
        var json = Run(new InstallOutcome("spotify", "Spotify.Spotify", InstallStatus.Failed, BlockedDetail)).ToJson();

        var old = SetupRun.FromJson(json);

        Assert.Equal(InstallStatus.Failed, Assert.Single(old.Apps).Status);
        Assert.Equal(FollowUpKind.Problem, Assert.Single(RunFollowUp.For(old, _ => "Spotify")).Kind);
        Assert.Equal(RunStatus.NeedsAttention, RunFollowUp.Status(old));
        Assert.False(old.Ok);
    }
}
