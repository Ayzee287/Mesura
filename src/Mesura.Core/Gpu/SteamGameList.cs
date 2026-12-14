using Mesura.Core.Facts;
using Mesura.Core.Normalize;
using Mesura.Core.Privacy;
using Mesura.Core.Raw;

namespace Mesura.Core.GpuControl;

/// <summary>An installed Steam game and the folder it is installed in, for choosing the game's program on the Graphics page (1.0 F7-02).</summary>
public sealed record SteamGame(string Name, string Folder)
{
    /// <summary>What assistive technology reads for the game: its name.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// The Steam games the Graphics page's per-game section offers (1.0 F7-02, research 07 H.1 #5): every app whose manifest names it and its install folder, in Steam's libraries as Steam's own files list
/// them. Steam's manifests do not say which program a game starts, so the page never guesses one: the user picks the .exe in the game's folder. Pure.
/// </summary>
public static class SteamGameList
{
    /// <summary>Steamworks Common Redistributables: a shared runtime package, not a game.</summary>
    public const int RedistributablesAppId = 228980;

    /// <summary>The games from Steam's files as the Steam source collected them (the diagnostic normaliser reads them).</summary>
    public static IReadOnlyList<SteamGame> FromCollected(SourceEntry<SteamData> steam, string userProfile) => From(SteamNormalizer.Normalize(steam), userProfile);

    /// <param name="steam">Steam's facts (paths carry <see cref="UserProfileRedactor.Placeholder"/> for the user's profile).</param>
    /// <param name="userProfile">The user's profile folder, put back in place of the placeholder.</param>
    public static IReadOnlyList<SteamGame> From(SteamFacts steam, string userProfile)
    {
        ArgumentNullException.ThrowIfNull(steam);
        ArgumentNullException.ThrowIfNull(userProfile);
        if (steam.Libraries is not { IsKnown: true, Value: { } libraries })
        {
            return [];
        }

        var games = new List<SteamGame>();
        foreach (var library in libraries)
        {
            if (library.Path is not { IsKnown: true, Value: { Length: > 0 } path } || library.Apps is not { IsKnown: true, Value: { } apps })
            {
                continue;
            }

            var root = path.Replace(UserProfileRedactor.Placeholder, userProfile, StringComparison.OrdinalIgnoreCase);
            foreach (var app in apps)
            {
                if (app.Name is not { IsKnown: true, Value: { Length: > 0 } name } || app.InstallDirectory is not { IsKnown: true, Value: { Length: > 0 } folder }
                    || app.AppId is { IsKnown: true, Value: RedistributablesAppId } || folder.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(folder))
                {
                    continue;
                }

                games.Add(new SteamGame(name.Trim(), Path.Combine(root, "steamapps", "common", folder)));
            }
        }

        return [.. games.DistinctBy(g => g.Folder, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
