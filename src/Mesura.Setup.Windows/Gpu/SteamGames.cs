using Mesura.Core.GpuControl;
using Mesura.Core.Privacy;
using Mesura.Core.Raw;
using Mesura.Platform.Windows;
using Mesura.Platform.Windows.Collectors;

namespace Mesura.Setup.Windows.Gpu;

/// <summary>
/// The installed Steam games, for the Graphics page's per-game section (1.0 F7-02). Read only: the same reading of Steam's registration and library files as the diagnostic scan
/// (<c>SteamCollector</c>), turned into names and folders by <see cref="SteamGameList"/>. Nothing is written and no game is started.
/// </summary>
public static class SteamGames
{
    /// <summary>The games, by name; empty when Steam is not registered for this user, and also when its library files were found but couldn't be read, which nothing logs. Any other failure is thrown and the caller logs it.</summary>
    public static IReadOnlyList<SteamGame> Read()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Read(() => SteamCollector.Collect(new UserProfileRedactor(home)), home);
    }

    internal static IReadOnlyList<SteamGame> Read(Func<SteamData> collect, string home)
    {
        try
        {
            return SteamGameList.FromCollected(SourceEntry.Ok(SteamCollector.Source, 0, collect()), home);
        }
        catch (SourceUnavailableException e) when (e.Reason == MissingReason.NotPresent)
        {
            return [];   // no Steam on this PC: nothing to list, and nothing went wrong
        }
        catch (SourceUnavailableException e)
        {
            throw new InvalidOperationException(e.Message, e);   // the type is Platform's own; callers know this one
        }
    }
}
