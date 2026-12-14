using Mesura.Core.GpuControl;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F7-02: the window reads one game's NVIDIA driver profile only through its own command line's read-only <c>gpu nvidia game --exe &lt;path&gt; --json</c>, with the path as one argument; a path that
/// is not a full .exe path is never passed. The command line is a stand-in here: nothing loads NVAPI.
/// </summary>
[Collection("fake-adlx")]
public sealed class F7GameReadingTests : IDisposable
{
    private readonly List<IReadOnlyList<string>> _asked = [];

    public void Dispose() => GpuCommandLineRunner.RunOverride = null;

    private void Answer(int exit, string text) => GpuCommandLineRunner.RunOverride = args =>
    {
        _asked.Add(args);
        return (exit, text);
    };

    private const string Found = """
        {
          "path": "C:\\Games\\Game\\game.exe",
          "profile": { "kind": "Found", "name": "Game", "predefined": true, "applicationCount": 2,
                       "applications": [ { "Name": "game.exe", "FriendlyName": "Game", "Predefined": true }, { "Name": "launcher.exe", "FriendlyName": null, "Predefined": true } ],
                       "status": "NVAPI_OK", "unavailable": null },
          "settings": [ { "key": "power-mode", "id": "0x1057EB71", "kind": "UserValue", "value": 1, "problem": null },
                        { "key": "low-latency", "id": "0x007BA09E", "kind": "Absent", "value": null, "problem": null } ],
          "validation": "Validation (NVIDIA): checked against a model only; held back until HW-N6 passes.",
          "failure": null
        }
        """;

    [Fact]
    public void The_reading_asks_the_read_only_verb_with_the_path_as_one_argument_and_maps_the_answer()
    {
        Answer(0, Found);

        var reading = GraphicsReadings.ReadNvidiaGame(@"C:\Games\My Game\game.exe");

        Assert.Equal([["gpu", "nvidia", "game", "--exe", @"C:\Games\My Game\game.exe", "--json"]], _asked);
        Assert.NotNull(reading?.Profile);
        Assert.True(reading!.Profile!.Usable);
        Assert.Equal(("Game", true, 2), (reading.Profile.ProfileName, reading.Profile.Predefined, reading.Profile.ApplicationCount));
        Assert.Equal(["game.exe", "launcher.exe"], reading.Profile.Applications.Select(a => a.Name));
        Assert.Equal([DrsSettings.PowerMode.Key, DrsSettings.LowLatency.Key], reading.Settings.Select(s => s.Setting.Key));
        Assert.Equal((DrsStateKind.UserValue, 1u), (reading.Settings[0].State!.Kind, reading.Settings[0].State!.Value!.Value));
        Assert.Equal(DrsStateKind.Absent, reading.Settings[1].State!.Kind);
    }

    [Fact]
    public void No_profile_is_reported_as_no_profile_and_nothing_else_is_asked()
    {
        Answer(0, """{ "profile": { "kind": "NoProfile", "name": null, "predefined": null, "applicationCount": null, "applications": [], "status": "NVAPI_EXECUTABLE_NOT_FOUND" }, "settings": [], "failure": null }""");

        var reading = GraphicsReadings.ReadNvidiaGame(@"C:\Games\Game\game.exe");

        Assert.Equal(NvidiaGameProfileKind.NoProfile, reading!.Profile!.Kind);
        Assert.False(reading.Profile.Usable);
        Assert.Single(_asked);
        Assert.DoesNotContain(_asked.SelectMany(a => a), a => a is "game-set" or "set" or "--apply");
    }

    [Theory]
    [InlineData("game.exe")]
    [InlineData(@"C:\Games\Game\game.bat")]
    [InlineData("")]
    public void A_path_that_is_not_a_full_exe_path_is_never_passed(string path)
    {
        Answer(0, Found);

        Assert.Null(GraphicsReadings.ReadNvidiaGame(path));
        Assert.Empty(_asked);
    }

    [Fact]
    public void An_answer_that_is_not_the_reading_is_unread_not_no_profile()
    {
        Answer(3, "NVAPI is not available here.");

        Assert.Null(GraphicsReadings.ReadNvidiaGame(@"C:\Games\Game\game.exe"));
    }
}
