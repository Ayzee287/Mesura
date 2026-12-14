using Mesura.Core.GpuControl;
using Mesura.Core.Privacy;
using Mesura.Core.Raw;
using Mesura.Platform.Windows.Collectors;

namespace Mesura.Setup.Windows.Gpu;

/// <summary>
/// The installed Steam games, for the Graphics page's per-game section (1.0 F7-02). Read only: the same reading of Steam's registration and library files as the diagnostic scan
/// (<c>SteamCollector</c>), turned into names and folders by <see cref="SteamGameList"/>. Nothing is written and no game is started.
/// </summary>
public static class SteamGames
{
    /// <summary>The games, by name; empty when Steam is not registered for this user or its files can't be read (a failure is logged by the caller, never shown as "no games").</summary>
    public static IReadOnlyList<SteamGame> Read()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var data = SteamCollector.Collect(new UserProfileRedactor(home));
        return SteamGameList.FromCollected(SourceEntry.Ok(SteamCollector.Source, 0, data), home);
    }
}
