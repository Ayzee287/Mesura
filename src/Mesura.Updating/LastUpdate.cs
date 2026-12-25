using Mesura.Core.Update;

namespace Mesura.Updating;

/// <summary>What the window's update card is about.</summary>
public enum UpdateCardKind
{
    None,
    Offer,
    Succeeded,
    Failed,
}

/// <summary>
/// What the last update left for the app to say (<see cref="UpdateStore.ResultFile"/>), and for how long. A success is said once, by the version that was installed. A failure is said at every
/// start, and before any offer of an update, until the user does something about it (<see cref="Acknowledge"/>) or this copy is that version or a newer one: the app's own start-up check finds
/// the same update again within seconds, and until 1.1.0 that offer took the message away before it could be read.
/// </summary>
public sealed class LastUpdate(UpdateStore store, string runningVersion)
{
    /// <summary>The result to show; <c>null</c> when there is nothing to say.</summary>
    public UpdateResult? Result { get; private set; }

    /// <exception cref="IOException">The record couldn't be read; it stays for the next start.</exception>
    public void Load()
    {
        Result = null;
        var result = UpdateResult.TryRead(store.Read(UpdateStore.ResultFile));
        var reached = AppVersion.TryParse(runningVersion) is { } running && AppVersion.TryParse(result?.To ?? "") is { } to && running >= to;
        switch (result?.Status)
        {
            case UpdateResult.Succeeded when reached:
                Result = result;
                store.Delete(UpdateStore.ResultFile);   // said once
                break;
            case UpdateResult.Failed when reached:
                store.Delete(UpdateStore.ResultFile);   // the version was installed another way since: the failure is history
                break;
            case UpdateResult.Failed:
                Result = result;   // the record stays on the disk until the user has acted
                break;
        }
    }

    /// <summary>What the card shows, given whether an update is waiting. Only a failure comes before an offer.</summary>
    public UpdateCardKind CardFor(bool updateOffered) => Result?.Status switch
    {
        UpdateResult.Failed => UpdateCardKind.Failed,
        _ when updateOffered => UpdateCardKind.Offer,
        UpdateResult.Succeeded => UpdateCardKind.Succeeded,
        _ => UpdateCardKind.None,
    };

    /// <summary>The user closed the message, tried again, or decided about the update: it is not said again.</summary>
    public void Acknowledge()
    {
        if (Result is { Status: UpdateResult.Failed })
        {
            store.Delete(UpdateStore.ResultFile);
        }

        Result = null;
    }
}
