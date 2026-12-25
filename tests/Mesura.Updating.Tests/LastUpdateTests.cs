using System.Text.Json;

namespace Mesura.Updating.Tests;

/// <summary>
/// What the last update left for the app to say, and for how long (WP2, 2026-12-19). Until 1.1.0 the app deleted the record of a failed update the moment it showed it, and its own start-up
/// check replaced the message with an offer of the same update about five seconds later: the user could miss that the update had failed at all.
/// </summary>
public sealed class LastUpdateTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mesura-last-" + Guid.NewGuid().ToString("N"));
    private readonly UpdateStore _store;

    public LastUpdateTests() => _store = new UpdateStore(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private void Record(string status, string from = "1.0.0", string to = "1.1.0", string reason = "") =>
        _store.WriteText(UpdateStore.ResultFile, JsonSerializer.Serialize(new UpdateResult(status, from, to, reason, status == UpdateResult.Failed ? 1603 : 0, "x.log", DateTimeOffset.Now), UpdateResult.Json));

    private LastUpdate Start(string running = "1.0.0")
    {
        var last = new LastUpdate(_store, running);
        last.Load();
        return last;
    }

    [Fact]
    public void A_failed_update_is_not_replaced_by_the_offer_of_the_same_update()
    {
        Record(UpdateResult.Failed, reason: "installer-failed-rolled-back");
        var last = Start();

        Assert.Equal(UpdateCardKind.Failed, last.CardFor(updateOffered: false));
        Assert.Equal(UpdateCardKind.Failed, last.CardFor(updateOffered: true));   // the start-up check found the same version again
    }

    [Fact]
    public void A_failed_update_is_still_said_after_Mesura_is_started_again()
    {
        Record(UpdateResult.Failed, reason: "installer-failed-rolled-back");

        Start();
        var second = Start();

        Assert.Equal(UpdateCardKind.Failed, second.CardFor(updateOffered: true));
        Assert.Equal("installer-failed-rolled-back", second.Result!.Reason);
    }

    [Fact]
    public void Once_the_user_has_acted_the_failure_is_gone_for_good_and_the_update_can_be_offered_again()
    {
        Record(UpdateResult.Failed);
        var last = Start();

        last.Acknowledge();

        Assert.Equal(UpdateCardKind.Offer, last.CardFor(updateOffered: true));
        Assert.Equal(UpdateCardKind.None, last.CardFor(updateOffered: false));
        Assert.Equal(UpdateCardKind.None, Start().CardFor(updateOffered: false));
    }

    [Theory]
    [InlineData("1.1.0")]   // installed by hand after the failure
    [InlineData("1.2.0")]
    public void A_failure_to_reach_a_version_this_copy_already_has_is_not_said(string running)
    {
        Record(UpdateResult.Failed, to: "1.1.0");

        Assert.Equal(UpdateCardKind.None, Start(running).CardFor(updateOffered: false));
        Assert.False(_store.Exists(UpdateStore.ResultFile));
    }

    [Fact]
    public void A_failure_that_names_no_target_version_is_said()
    {
        Record(UpdateResult.Failed, to: "", reason: "elevation-declined");   // the elevated stage refused before it knew the version

        Assert.Equal(UpdateCardKind.Failed, Start().CardFor(updateOffered: true));
    }

    [Fact]
    public void A_successful_update_has_its_own_state_and_is_said_once()
    {
        Record(UpdateResult.Succeeded);

        Assert.Equal(UpdateCardKind.Succeeded, Start("1.1.0").CardFor(updateOffered: false));
        Assert.Equal(UpdateCardKind.None, Start("1.1.0").CardFor(updateOffered: false));
    }

    [Fact]
    public void After_a_successful_update_a_newer_version_is_still_offered()
    {
        Record(UpdateResult.Succeeded);

        Assert.Equal(UpdateCardKind.Offer, Start("1.1.0").CardFor(updateOffered: true));
    }

    [Fact]
    public void A_success_this_copy_is_not_running_says_nothing_and_keeps_the_record()
    {
        Record(UpdateResult.Succeeded, to: "1.1.0");

        Assert.Equal(UpdateCardKind.None, Start("1.0.0").CardFor(updateOffered: false));
        Assert.True(_store.Exists(UpdateStore.ResultFile));   // the updated copy says it on its first start
    }

    [Fact]
    public void Without_a_record_or_with_a_damaged_one_only_an_offer_is_shown()
    {
        Assert.Equal(UpdateCardKind.None, Start().CardFor(updateOffered: false));
        _store.WriteText(UpdateStore.ResultFile, "{ not json");
        Assert.Equal(UpdateCardKind.Offer, Start().CardFor(updateOffered: true));
    }
}
