using Mesura.Core.Raw;
using Mesura.Platform.Windows;
using Mesura.Setup.Windows.Gpu;
using Xunit;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>A PC without Steam is an ordinary PC: until 2026-12-25 the Graphics page took it for a failure and said that this PC's graphics couldn't be read.</summary>
public class SteamGamesTests
{
    [Fact]
    public void Without_Steam_there_are_no_games_and_no_failure() =>
        Assert.Empty(SteamGames.Read(() => throw new SourceUnavailableException(MissingReason.NotPresent, "Steam is not installed for this user"), @"C:\Users\Someone"));

    [Fact]
    public void A_reading_that_was_refused_is_a_failure_callers_know() =>
        Assert.Throws<InvalidOperationException>(() => SteamGames.Read(() => throw new SourceUnavailableException(MissingReason.AccessDenied, "refused"), @"C:\Users\Someone"));

    [Fact]
    public void Another_failure_still_reaches_the_caller_to_be_logged() =>
        Assert.Throws<IOException>(() => SteamGames.Read(() => throw new IOException("in use"), @"C:\Users\Someone"));
}
