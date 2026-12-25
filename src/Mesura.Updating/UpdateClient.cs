using System.Net;
using System.Net.Http.Headers;
using Mesura.Core.Update;

namespace Mesura.Updating;

/// <summary>Why a check or a download didn't finish, in terms the app can say plainly (the raw message goes to the technical details).</summary>
public enum UpdateFailure
{
    None,
    Offline,
    Timeout,
    ServerError,
    NotFound,
    Rejected,
    DiskFull,
    AccessDenied,
    Corrupt,
    Cancelled,
    Other,
}

/// <summary>
/// What the app wants checked: the installed version, the channel, what the user has said so far, and whom to trust. <paramref name="Marks"/> are the replay marks per
/// channel (MQ-10); without them every manifest is judged against <see cref="UpdateState.HighestSequence"/>, as before.
/// </summary>
public sealed record UpdateRequest(string InstalledVersion, string Channel, UpdateState State, IReadOnlyList<string> TrustedKeys, string Architecture = "x64", string? BaseUrl = null,
    string? Language = null, UpdateMarks? Marks = null);

/// <summary>A manifest a check accepted (judged and signed, not refused), whose sequence raises its channel's replay mark.</summary>
public sealed record FeedSequence(string Feed, long Sequence);

/// <summary>
/// The outcome of a check. <see cref="ManifestBytes"/> and <see cref="Signature"/> are those of the chosen manifest, kept so a download is verified against exactly what
/// was judged. <see cref="Feed"/> is the channel the chosen manifest is signed for (a Preview user may be offered a Stable release); <see cref="Accepted"/> the manifests
/// that raise a replay mark; <see cref="Notes"/> what the log should keep (a feed that couldn't be read or was refused while the other answered).
/// </summary>
public sealed record UpdateCheckResult(UpdateCheck? Check, UpdateFailure Failure, string Detail, byte[]? ManifestBytes = null, string? Signature = null,
    string? Feed = null, IReadOnlyList<FeedSequence>? Accepted = null, IReadOnlyList<string>? Notes = null)
{
    public bool Reached => Failure == UpdateFailure.None;
}

/// <summary>
/// Asks the update server what is new (docs/updates.md). Two small files per channel: <c>update-&lt;channel&gt;.json</c> and its
/// <c>.sig</c>. Stable reads the Stable files; Preview reads the Stable and the Preview files in parallel and is offered the newer release (product quality,
/// Phase 3; audit spec 02). Short timeouts, no retries (the next launch asks again), never throws: a server that is down, slow, missing or
/// lying leaves the installed version running and gives a <see cref="UpdateFailure"/> the app can say in a sentence.
/// </summary>
public sealed class UpdateClient : IDisposable
{
    public const string DefaultBase = "https://github.com/Ayzee287/Mesura/releases";
    public const string BaseVariable = "MESURA_UPDATE_BASE";
    private const int MaxManifestBytes = 256 * 1024;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(12);

    private readonly HttpClient _http;

    public UpdateClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mesura", typeof(UpdateClient).Assembly.GetName().Version?.ToString(3) ?? "0"));
    }

    /// <summary>The place a channel's manifest is published: stable on the latest release, preview on a rolling pre-release.</summary>
    public static string ManifestUrl(string channel, string? baseUrl = null)
    {
        var root = (baseUrl ?? Environment.GetEnvironmentVariable(BaseVariable) ?? DefaultBase).TrimEnd('/');
        var name = $"update-{channel.ToLowerInvariant()}.json";
        return baseUrl is null && Environment.GetEnvironmentVariable(BaseVariable) is null
            ? channel.Equals("preview", StringComparison.OrdinalIgnoreCase) ? $"{root}/download/preview/{name}" : $"{root}/latest/download/{name}"
            : $"{root}/{name}"; // a custom base (a test server, a mirror) serves the files flat
    }

    public async Task<UpdateCheckResult> CheckAsync(UpdateRequest request, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(CheckTimeout);
        var marks = request.Marks ?? new UpdateMarks(request.State.HighestSequence, request.State.HighestSequence);
        var now = DateTimeOffset.UtcNow;
        var feeds = UpdateChannels.IsPreview(request.Channel) ? UpdateChannels.Feeds(request.Channel) : [request.Channel];
        var fetched = await Task.WhenAll(feeds.Select(feed => FetchAsync(feed, request, marks, now, limit.Token, cancel)));

        // A manifest that couldn't be read, or was refused, never weakens the judgement of the other (spec 02 §7, invariant 9); it is kept for the log.
        var notes = fetched.Where(f => f.Failure != UpdateFailure.None).Select(f => $"{f.Feed}: {f.Failure} {f.Detail}").ToList();
        var judged = fetched.Where(f => f.Failure == UpdateFailure.None).ToList();
        if (judged.Count == 0)
        {
            var worst = fetched.OrderBy(f => Severity(f.Failure)).First();
            return new UpdateCheckResult(worst.Check, worst.Failure, worst.Detail, Feed: worst.Feed, Notes: notes);
        }

        var choice = UpdateSelection.Choose([.. judged.Select(f => new FeedCheck(f.Feed, f.Check!))], request.State, now)!;
        if (choice.Note.Length > 0)
        {
            notes.Add(choice.Note);
        }

        var chosen = judged.First(f => string.Equals(f.Feed, choice.Feed, StringComparison.OrdinalIgnoreCase));
        return new UpdateCheckResult(choice.Check, UpdateFailure.None, "", chosen.Bytes, chosen.Signature, choice.Feed,
            [.. judged.Where(f => f.Check!.Manifest is not null).Select(f => new FeedSequence(f.Feed, f.Check!.Manifest!.Sequence))], notes);
    }

    private sealed record Fetched(string Feed, UpdateCheck? Check, UpdateFailure Failure, string Detail, byte[]? Bytes = null, string? Signature = null);

    /// <summary>One feed: its manifest and signature, judged under the channel name it is signed for, with that channel's replay mark and no skip or reminder.</summary>
    private async Task<Fetched> FetchAsync(string feed, UpdateRequest request, UpdateMarks marks, DateTimeOffset now, CancellationToken token, CancellationToken userCancel)
    {
        var url = ManifestUrl(feed, request.BaseUrl);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || !(parsed.Scheme == Uri.UriSchemeHttps || (parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback)))
        {
            return new Fetched(feed, null, UpdateFailure.Rejected, "insecure-url"); // an update source is https, or this PC itself (a local test server)
        }

        try
        {
            var manifest = await GetAsync(url, MaxManifestBytes, token);
            var signature = System.Text.Encoding.ASCII.GetString(await GetAsync(url + ".sig", 4096, token));
            var check = UpdatePolicy.Evaluate(manifest, signature, request.TrustedKeys, request.InstalledVersion, feed, request.Architecture, now,
                UpdateSelection.JudgeState(marks, feed), request.Language);
            return check.Outcome == UpdateOutcome.Rejected
                ? new Fetched(feed, check, UpdateFailure.Rejected, check.Reason)
                : new Fetched(feed, check, UpdateFailure.None, "", manifest, signature.Trim());
        }
        catch (Exception e)
        {
            var failed = Classify(e, userCancel);
            return new Fetched(feed, null, failed.Failure, failed.Detail);
        }
    }

    /// <summary>When every feed failed, the one reported (spec 02 §3.3): the user's cancel, then a refusal, then a server fault, then "not published", then the network.</summary>
    private static int Severity(UpdateFailure failure) => failure switch
    {
        UpdateFailure.Cancelled => 0,
        UpdateFailure.Rejected => 1,
        UpdateFailure.ServerError => 2,
        UpdateFailure.Other => 3,
        UpdateFailure.NotFound => 4,
        UpdateFailure.Offline => 5,
        UpdateFailure.Timeout => 6,
        _ => 7,
    };

    private async Task<byte[]> GetAsync(string url, int maxBytes, CancellationToken cancel)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 0 and var length && length > maxBytes)
        {
            throw new InvalidDataException($"The response is {length} bytes; at most {maxBytes} are read.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
            {
                throw new InvalidDataException($"The response is longer than {maxBytes} bytes.");
            }
        }

        return buffer.ToArray();
    }

    internal static UpdateCheckResult Classify(Exception e, CancellationToken userCancel)
    {
        var (failure, detail) = e switch
        {
            OperationCanceledException when userCancel.IsCancellationRequested => (UpdateFailure.Cancelled, "cancelled"),
            OperationCanceledException or TimeoutException => (UpdateFailure.Timeout, "timed out"),
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } => (UpdateFailure.NotFound, "404"),
            HttpRequestException { StatusCode: { } code } => (UpdateFailure.ServerError, ((int)code).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            HttpRequestException h => (UpdateFailure.Offline, h.Message),
            InvalidDataException => (UpdateFailure.Rejected, e.Message),
            _ => (UpdateFailure.Other, e.Message),
        };
        return new UpdateCheckResult(null, failure, detail);
    }

    public HttpClient Http => _http;

    public void Dispose() => _http.Dispose();
}
