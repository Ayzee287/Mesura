using System.Security.Cryptography;
using System.Text;
using Mesura.Core.Update;

namespace Mesura.Updating.Tests;

/// <summary>
/// Product quality, Phase 3 (audit spec 02): the client against a local stand-in server. Stable reads only the Stable files; Preview reads both, in parallel, and is
/// offered the newer release, judged under the channel it is signed for, with one replay mark per channel (MQ-10). A feed that is missing, refused or unreachable
/// never weakens the other's answer; when both fail, the more serious failure is reported. The package downloaded is exactly the one the chosen manifest names.
/// Nothing here reaches the real update server.
/// </summary>
public sealed class UpdateChannelFlowTests : IDisposable
{
    private const string Base = "http://127.0.0.1:9/updates";
    private static readonly (byte[] Private, byte[] Public) Keys = UpdateSignature.NewKeyPair();
    private static readonly (byte[] Private, byte[] Public) Stranger = UpdateSignature.NewKeyPair();
    private static readonly string[] Trusted = [Convert.ToBase64String(Keys.Public)];

    private readonly string _data = Path.Combine(Path.GetTempPath(), "mesura-chan-" + Guid.NewGuid().ToString("N")[..8], "Дата с пробелом");
    private readonly FakeServer _server = new();
    private readonly Dictionary<string, byte[]> _packages = [];

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_data)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void Publish(string channel, string version, long sequence, DateTimeOffset? expires = null, byte[]? signWith = null)
    {
        var package = _packages.TryGetValue(version, out var known) ? known : _packages[version] = RandomNumberGenerator.GetBytes(50_000);
        var manifest = new UpdateManifest(1, channel, version, sequence, DateTimeOffset.UtcNow.AddHours(-1), expires ?? DateTimeOffset.UtcNow.AddDays(120),
            new Dictionary<string, string> { ["en"] = $"Notes for {version}." },
            [new UpdatePackage("msi", "x64", $"{Base}/Mesura-{version}.msi", Convert.ToHexStringLower(SHA256.HashData(package)), package.Length)]);
        var bytes = manifest.ToJson();
        _server.Files[$"{Base}/update-{channel}.json"] = bytes;
        _server.Files[$"{Base}/update-{channel}.json.sig"] = Encoding.ASCII.GetBytes(UpdateSignature.Sign(bytes, signWith ?? Keys.Private));
        _server.Files[$"{Base}/Mesura-{version}.msi"] = package;
    }

    private async Task<UpdateCheckResult> Check(string installed, string channel, UpdateMarks? marks = null, UpdateState? state = null)
    {
        using var client = new UpdateClient(_server);
        return await client.CheckAsync(new UpdateRequest(installed, channel, state ?? new UpdateState(), Trusted, "x64", Base, Marks: marks ?? new UpdateMarks()),
            TestContext.Current.CancellationToken);
    }

    // ---- the matrix of the brief (1-8, 14-17) -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Stable_users_read_only_stable_whether_stable_or_preview_is_newer()
    {
        Publish("stable", "1.0.1", 100);
        Publish("preview", "1.1.0-rc1", 200);

        var result = await Check("1.0.0", "stable");   // 1 and 2

        Assert.Equal((UpdateOutcome.Available, "1.0.1", "stable"), (result.Check!.Outcome, result.Check.Manifest!.Version, result.Feed));
        Assert.DoesNotContain(_server.Requests, r => r.Contains("update-preview", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1.0.1", "1.1.0-rc1", "1.1.0-rc1", "preview")]   // 4: Preview newer
    [InlineData("1.2.0", "1.1.0-rc1", "1.2.0", "stable")]        // 3, 6: Stable newer than the preview
    [InlineData("1.1.0", "1.1.0", "1.1.0", "stable")]            // the same release in both: Stable's
    public async Task Preview_users_read_both_and_are_offered_the_newer_with_its_channel(string stable, string preview, string offered, string feed)
    {
        Publish("stable", stable, 100);
        Publish("preview", preview, 200);

        var result = await Check("1.0.0", "preview");   // 5: both available

        Assert.True(result.Reached);
        Assert.Equal((UpdateOutcome.Available, offered, feed), (result.Check!.Outcome, result.Check.Manifest!.Version, result.Feed));
        Assert.Contains(_server.Requests, r => r.EndsWith("update-stable.json", StringComparison.Ordinal));
        Assert.Contains(_server.Requests, r => r.EndsWith("update-preview.json", StringComparison.Ordinal));
        Assert.Equal([("stable", 100L), ("preview", 200L)], result.Accepted!.Select(a => (a.Feed, a.Sequence)).OrderBy(a => a.Feed == "preview"));
    }

    [Fact]
    public async Task Stable_user_with_only_a_preview_manifest_published_gets_not_published()
    {
        Publish("preview", "1.1.0-rc1", 200);   // 7

        var result = await Check("1.0.0", "stable");

        Assert.Equal(UpdateFailure.NotFound, result.Failure);
        Assert.Null(result.Check);
    }

    [Fact]
    public async Task Preview_user_with_only_a_stable_manifest_published_gets_stable_and_the_missing_preview_is_only_logged()
    {
        Publish("stable", "1.0.1", 100);   // 8: today's live state (no preview release)

        var result = await Check("1.0.0", "preview");

        Assert.True(result.Reached);
        Assert.Equal(("1.0.1", "stable"), (result.Check!.Manifest!.Version, result.Feed));
        Assert.Contains(result.Notes!, n => n.StartsWith("preview: NotFound", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Switching_preview_to_stable_after_a_newer_preview_manifest_accepts_the_stable_one()
    {
        // 14 (MQ-10): the preview manifest was signed later than the Stable one; its sequence raised only the Preview mark.
        Publish("stable", "1.0.1", 1_797_000_000);
        Publish("preview", "1.1.0-rc1", 1_799_000_000);
        var marks = new UpdateMarks();
        foreach (var accepted in (await Check("1.0.0", "preview", marks)).Accepted!)
        {
            marks = marks.Raise(accepted.Feed, accepted.Sequence);
        }

        var onStable = await Check("1.0.0", "stable", marks);

        Assert.True(onStable.Reached, onStable.Detail);
        Assert.Equal(("1.0.1", "stable"), (onStable.Check!.Manifest!.Version, onStable.Feed));

        // The same with one shared mark (1.0.0's behaviour) refused it as a replay.
        var shared = await Check("1.0.0", "stable", new UpdateMarks(1_799_000_000, 1_799_000_000));
        Assert.Equal(("replay", UpdateFailure.Rejected), (shared.Detail, shared.Failure));
    }

    [Fact]
    public async Task A_preview_build_on_stable_is_never_offered_the_older_stable_release()
    {
        Publish("stable", "1.0.1", 100);   // 15: a downgrade is never offered

        var result = await Check("1.1.0-rc1", "stable");

        Assert.Equal(UpdateOutcome.UpToDate, result.Check!.Outcome);
    }

    [Fact]
    public async Task Equal_versions_are_up_to_date_on_both_channels()
    {
        Publish("stable", "1.0.0", 100);   // 16
        Publish("preview", "1.0.0", 200);

        Assert.Equal(UpdateOutcome.UpToDate, (await Check("1.0.0", "stable")).Check!.Outcome);
        Assert.Equal(UpdateOutcome.UpToDate, (await Check("1.0.0", "preview")).Check!.Outcome);
    }

    // ---- signatures, replay, expiry (9-13) --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_preview_manifest_with_a_wrong_signature_leaves_stables_answer_and_is_noted()
    {
        Publish("stable", "1.0.1", 100);
        Publish("preview", "9.0.0-rc1", 200, signWith: Stranger.Private);   // 10

        var result = await Check("1.0.0", "preview");

        Assert.True(result.Reached);
        Assert.Equal("1.0.1", result.Check!.Manifest!.Version);
        Assert.Contains(result.Notes!, n => n.Contains("preview: Rejected signature", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Accepted!, a => a.Feed == "preview");   // a refused manifest raises no mark
    }

    [Fact]
    public async Task A_stable_manifest_with_a_wrong_signature_leaves_the_previews_answer()
    {
        Publish("stable", "1.0.1", 100, signWith: Stranger.Private);   // 9
        Publish("preview", "1.1.0-rc1", 200);

        var preview = await Check("1.0.0", "preview");
        Assert.Equal(("1.1.0-rc1", "preview"), (preview.Check!.Manifest!.Version, preview.Feed));

        var stable = await Check("1.0.0", "stable");
        Assert.Equal((UpdateFailure.Rejected, "signature"), (stable.Failure, stable.Detail));
    }

    [Fact]
    public async Task A_manifest_signed_for_the_other_channel_is_refused_under_its_own_name()
    {
        // 11: the Preview manifest and its valid signature copied over the Stable files.
        Publish("preview", "1.1.0-rc1", 200);
        _server.Files[$"{Base}/update-stable.json"] = _server.Files[$"{Base}/update-preview.json"];
        _server.Files[$"{Base}/update-stable.json.sig"] = _server.Files[$"{Base}/update-preview.json.sig"];

        var stable = await Check("1.0.0", "stable");
        Assert.Equal((UpdateFailure.Rejected, "channel"), (stable.Failure, stable.Detail));

        // On Preview the copied Stable file is refused and the genuine Preview one still answers.
        var preview = await Check("1.0.0", "preview");
        Assert.Equal(("1.1.0-rc1", "preview"), (preview.Check!.Manifest!.Version, preview.Feed));
        Assert.Contains(preview.Notes!, n => n.Contains("stable: Rejected channel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_older_manifest_of_either_channel_is_a_replay_against_that_channels_own_mark()
    {
        Publish("stable", "1.0.1", 100);   // 12, 13
        Publish("preview", "1.1.0-rc1", 200);

        var stable = await Check("1.0.0", "stable", new UpdateMarks(Stable: 101));
        Assert.Equal((UpdateFailure.Rejected, "replay"), (stable.Failure, stable.Detail));

        var preview = await Check("1.0.0", "preview", new UpdateMarks(Stable: 0, Preview: 201));
        Assert.Equal(("1.0.1", "stable"), (preview.Check!.Manifest!.Version, preview.Feed));   // the replayed preview is ignored; Stable still answers
        Assert.Contains(preview.Notes!, n => n.Contains("preview: Rejected replay", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_expired_manifest_is_refused_as_expired()
    {
        Publish("stable", "1.0.1", 100, expires: DateTimeOffset.UtcNow.AddMinutes(-1));

        var result = await Check("1.0.0", "stable");

        Assert.Equal((UpdateFailure.Rejected, "expired"), (result.Failure, result.Detail));
    }

    [Fact]
    public async Task A_damaged_manifest_is_refused_and_on_preview_the_other_feed_still_answers()
    {
        // 19: one byte of the Preview manifest changed after signing, then a file that is not a manifest at all; neither is read as data.
        Publish("stable", "1.0.1", 100);
        Publish("preview", "1.1.0-rc1", 200);
        var damaged = (byte[])_server.Files[$"{Base}/update-preview.json"].Clone();
        damaged[damaged.Length / 2] ^= 0x01;
        _server.Files[$"{Base}/update-preview.json"] = damaged;

        var preview = await Check("1.0.0", "preview");
        Assert.Equal(("1.0.1", "stable"), (preview.Check!.Manifest!.Version, preview.Feed));
        Assert.Contains(preview.Notes!, n => n.Contains("preview: Rejected signature", StringComparison.Ordinal));
        Assert.DoesNotContain(preview.Accepted!, a => a.Feed == "preview");

        _server.Files[$"{Base}/update-stable.json"] = Encoding.UTF8.GetBytes("<html>not a manifest</html>");
        var stable = await Check("1.0.0", "stable");
        Assert.Equal(UpdateFailure.Rejected, stable.Failure);
        Assert.Null(stable.Check?.Manifest);
    }

    // ---- both failing, one unreachable (17, 18) ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task When_both_feeds_fail_the_more_serious_failure_is_reported()
    {
        Publish("stable", "1.0.1", 100, signWith: Stranger.Private);   // stable refused, preview not published

        var result = await Check("1.0.0", "preview");

        Assert.Equal((UpdateFailure.Rejected, "signature", "stable"), (result.Failure, result.Detail, result.Feed));
        Assert.Equal(2, result.Notes!.Count);

        _server.Files.Clear();
        Assert.Equal(UpdateFailure.NotFound, (await Check("1.0.0", "preview")).Failure);   // 17: nothing published anywhere
        _server.Offline = true;
        Assert.Equal(UpdateFailure.Offline, (await Check("1.0.0", "preview")).Failure);    // 18
    }

    // ---- what is downloaded is what was chosen (20, 21) -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_package_downloaded_for_a_preview_user_is_the_chosen_manifests_and_a_swapped_one_is_caught()
    {
        Publish("stable", "1.0.1", 100);
        Publish("preview", "1.1.0-rc1", 200);
        var result = await Check("1.0.0", "preview");
        var store = new UpdateStore(_data);
        using var http = new HttpClient(_server);

        var download = await new UpdateDownloader(http, store).DownloadAsync(result.Check!, result.ManifestBytes!, result.Signature!, null, TestContext.Current.CancellationToken);

        Assert.True(download.Ok, download.Detail);
        Assert.Equal(_packages["1.1.0-rc1"], File.ReadAllBytes(download.PackagePath!));

        // The other feed's package under the chosen name: the signed hash catches it.
        _server.Files[$"{Base}/Mesura-1.1.0-rc1.msi"] = _packages["1.0.1"];
        var swapped = await new UpdateDownloader(http, new UpdateStore(_data + "2")).DownloadAsync(result.Check!, result.ManifestBytes!, result.Signature!, null, TestContext.Current.CancellationToken);
        Assert.Equal(UpdateFailure.Corrupt, swapped.Failure);
    }
}
