using System.Diagnostics;
using System.Text.Json;
using Mesura.Core.GpuControl;
using Mesura.Core.Support;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F6 (F6-02): the <c>gpu</c> verbs answer alike. The built command line is run as a real process with every experimental switch off and its data folder in a temporary folder, only along paths
/// that end before a driver library is loaded: a malformed call exits 2 with the usage, a held-back write exits 2 with the held-back sentence and writes nothing, and the read verbs that need no
/// driver answer in JSON. Exit 0/1/3 of the paths that do reach a driver are the writers' outcomes, mapped in one place each (<c>PrintNvidia</c>, <c>Print</c>) and covered by the writer tests; the
/// whole table is in docs/graphics-1.0.md. Nothing here reads or writes a real driver or the registry.
/// </summary>
public sealed class GpuVerbConsistencyTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("mesura-gpu-verbs-").FullName;

    public void Dispose() => Directory.Delete(_data, recursive: true);

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mesura.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (Mesura.slnx) wasn't found above the test folder.");
    }

    /// <summary>The command line of the same configuration as this test assembly (the solution build makes both).</summary>
    private static string Cli()
    {
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
        var path = Path.Combine(RepoRoot(), "src", "Mesura.Cli", "bin", configuration, "net10.0-windows", "win-x64", "mesura.exe");
        Assert.True(File.Exists(path), $"The command line was not built: {path} (build Mesura.slnx).");
        return path;
    }

    private (int Exit, string Out, string Error) Run(params string[] args) => RunWith(null, args);

    /// <summary>Runs the command line with <paramref name="switches"/> as its experimental switches (<c>null</c>: none). Used only along paths that end before a driver library is loaded.</summary>
    private (int Exit, string Out, string Error) RunWith(string? switches, params string[] args)
    {
        var start = new ProcessStartInfo(Cli()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        start.Environment[DataFolder.OverrideVariable] = _data;
        start.Environment.Remove(Experimental.Variable);
        if (switches is not null)
        {
            start.Environment[Experimental.Variable] = switches;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.True(process.WaitForExit(60_000), "the command line didn't finish");
        return (process.ExitCode, output.Result, error.Result);
    }

    /// <summary>Malformed calls of every verb: exit 2 with the usage (or the verb's own line), before any driver is loaded.</summary>
    public static TheoryData<string[]> Malformed() => new()
    {
        new[] { "gpu" },
        new[] { "gpu", "intel" },
        new[] { "gpu", "amd", "--bogus" },
        new[] { "gpu", "amd", "set", "chill", "on" },                     // F3-02 is deferred: no such setting
        new[] { "gpu", "amd", "set", "freesync", "on" },                  // a display setting without --display
        new[] { "gpu", "amd", "set", "frtc", "on" },                      // the target without --fps
        new[] { "gpu", "amd", "set", "antilag", "on", "--change", "nope" },
        new[] { "gpu", "nvidia", "--bogus" },
        new[] { "gpu", "nvidia", "set", "power-mode", "NOT_A_VALUE" },
        new[] { "gpu", "nvidia", "set", "power-mode", "PREFER_MAX", "--change", "nope" },
        new[] { "gpu", "nvidia", "game" },
        new[] { "gpu", "nvidia", "game", "--exe", "game.exe" },          // not a full path
        new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\g\game.exe", "frame-limit", "100" },   // owner decision Q-1: refused whatever it names (see below)
        new[] { "gpu", "nvidia", "vrr-set" },
        new[] { "gpu", "vrr", "--bogus" },
        new[] { "gpu", "bar", "--bogus" },
        new[] { "gpu", "roles", "--bogus" },
        new[] { "gpu", "graphics", "--bogus" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void A_malformed_call_exits_2_with_its_usage_and_changes_nothing(string[] args)
    {
        var (exit, _, error) = Run(args);

        Assert.Equal(2, exit);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.DoesNotContain(Directory.EnumerateFiles(_data, "*", SearchOption.AllDirectories), f => !f.Contains("logs", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every write that is held back in this build: exit 2 with the one held-back sentence, before a writer is reached; nothing is recorded.</summary>
    public static TheoryData<string[]> HeldBackWrites() => new()
    {
        new[] { "gpu", "nvidia", "set", "power-mode", "PREFER_MAX", "--apply" },
        new[] { "gpu", "nvidia", "set", "low-latency", "1", "--apply" },
        new[] { "gpu", "nvidia", "set", "shader-cache-size", "UNLIMITED", "--apply" },
        new[] { "gpu", "nvidia", "set", "frame-limit", "100", "--apply" },
        new[] { "gpu", "nvidia", "vrr-set", "--refresh", "144", "--limit", "138", "--limit-change", "20261205T1200000000001Z-gpu-nvidia", "--apply" },
        new[] { "gpu", "amd", "set", "frtc", "on", "--fps", "138", "--apply" },
        // F5-02 (owner decision D1): the 0.6 AMD writes are held back too, on and off, from the user's command and from the engine's (a --change id it journaled first).
        new[] { "gpu", "amd", "set", "antilag", "on", "--apply" },
        new[] { "gpu", "amd", "set", "antilag", "off", "--apply" },
        new[] { "gpu", "amd", "set", "antilag", "on", "--gpu", "0", "--change", "20261205T1200000000001Z-gpu-antilag", "--apply" },
        new[] { "gpu", "amd", "set", "sam", "on", "--apply" },
        new[] { "gpu", "amd", "set", "sam", "off", "--apply" },
        new[] { "gpu", "amd", "set", "freesync", "on", "--display", "0", "--apply" },
        new[] { "gpu", "amd", "set", "freesync", "off", "--display", "0", "--apply" },
    };

    [Theory]
    [MemberData(nameof(HeldBackWrites))]
    public void A_held_back_write_exits_2_with_the_held_back_sentence_and_records_nothing(string[] args)
    {
        var (exit, _, error) = Run(args);

        Assert.Equal(2, exit);
        Assert.Contains("held back in this build until it is validated on real hardware (OD-5); nothing was changed.", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_data, "Setup", "gpu")) && Directory.EnumerateFiles(Path.Combine(_data, "Setup", "gpu"), "*", SearchOption.AllDirectories).Any());
        Assert.False(Directory.Exists(Path.Combine(_data, "Setup", "nvidia")) && Directory.EnumerateFiles(Path.Combine(_data, "Setup", "nvidia"), "*", SearchOption.AllDirectories).Any());
    }

    /// <summary>
    /// 1.0.0 Stable (owner, 2026-12-14; OD-5): the command line the installer ships (Release) ignores <c>MESURA_EXPERIMENTAL</c>, so even <c>all</c> leaves every held-back write held back. A Debug
    /// command line reads the switch (that is how the hardware procedures reach a writer), so there the case is skipped rather than run against a driver.
    /// </summary>
    [Theory]
    [MemberData(nameof(HeldBackWrites))]
    public void In_a_release_build_no_experimental_switch_lifts_a_held_back_write(string[] args)
    {
        if (!Cli().Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) && Experimental.SwitchesReadable)
        {
            Assert.Skip("A Debug command line reads MESURA_EXPERIMENTAL by design; the Release run of this test is the one that counts.");
        }

        var (exit, _, error) = RunWith("all", args);

        Assert.Equal(2, exit);
        Assert.Contains("held back in this build until it is validated on real hardware (OD-5); nothing was changed.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Experimental switches on", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Owner decision Q-1 (with OD-6): per game is read only. <c>gpu nvidia game-set</c> refuses with or without <c>--apply</c>, whatever it names, and even with the NVIDIA switch on: exit 2 with the
    /// Q-1 sentence, no write lock, no record, no NVAPI (the switch-on run proves the refusal is not a hold-back that a switch lifts).
    /// </summary>
    public static TheoryData<string?, string[]> GameSets() => new()
    {
        { null, new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\Game\game.exe", "power-mode", "PREFER_MAX", "--apply" } },
        { null, new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\Game\game.exe", "low-latency", "1", "--apply" } },
        { null, new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\Game\game.exe", "power-mode", "PREFER_MAX" } },
        { null, new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\Game\game.exe", "low-latency", "1" } },
        { null, new[] { "gpu", "nvidia", "game-set" } },
        { Experimental.GraphicsNvidia, new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\Game\game.exe", "power-mode", "PREFER_MAX", "--apply" } },
        { Experimental.GraphicsNvidia, new[] { "gpu", "nvidia", "game-set", "--exe", @"C:\Games\Game\game.exe", "low-latency", "1", "--apply" } },
        { "all", new[] { "gpu", "nvidia", "Game-Set", "--exe", @"C:\Games\Game\game.exe", "low-latency", "1", "--apply" } },
    };

    [Theory]
    [MemberData(nameof(GameSets))]
    public void Game_set_refuses_with_the_q1_sentence_writes_nothing_and_no_switch_lifts_it(string? switches, string[] args)
    {
        var (exit, output, error) = RunWith(switches, args);

        Assert.Equal(2, exit);
        Assert.Contains("Per-game NVIDIA settings are read only in Mesura (owner decision Q-1): power mode and Low Latency are set in the Base Profile only (OD-6)", error, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("held back in this build", error, StringComparison.Ordinal);   // not a hold-back: withdrawn
        Assert.True(string.IsNullOrEmpty(output));
        Assert.DoesNotContain(Directory.EnumerateFiles(_data, "*", SearchOption.AllDirectories), f => !f.Contains("logs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_held_back_set_is_exactly_the_switch_table_of_graphics_validation()
    {
        // The command line's hold-back is GraphicsValidation.CommandLineSwitch: NVIDIA's writers and every AMD write; Anti-Lag, SAM and FreeSync were released command-line writes before 1.0 and
        // are held back since F5-02 (owner decision D1).
        Assert.Equal(Experimental.GraphicsNvidia, GraphicsValidation.CommandLineSwitch("nvidia", "power-mode"));
        Assert.Equal(Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch("amd", "frtc"));
        Assert.Equal(Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch("amd", "antilag"));
        Assert.Equal(Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch("amd", "sam"));
        Assert.Equal(Experimental.GraphicsAmd, GraphicsValidation.CommandLineSwitch("amd", "freesync"));
        Assert.Null(GraphicsValidation.CommandLineSwitch("amd", "chill"));
        Assert.Null(GraphicsValidation.CommandLineSwitch("intel", "antilag"));
    }

    [Theory]
    [InlineData("amd")]
    [InlineData("nvidia")]
    public void The_changes_lists_answer_in_json_without_a_driver_and_an_empty_history_is_an_empty_array(string vendor)
    {
        var (exit, output, _) = Run("gpu", vendor, "changes", "--json");

        Assert.Equal(0, exit);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(JsonValueKind.Array, json.RootElement.ValueKind);
        Assert.Equal(0, json.RootElement.GetArrayLength());
    }

    [Fact]
    public void The_usage_lists_every_verb_once_and_the_graphics_report()
    {
        var (_, _, error) = Run("gpu");

        foreach (var verb in new[] { "gpu amd [--json]", "gpu amd set", "gpu amd undo", "gpu amd changes [--json]", "gpu nvidia [--json]", "gpu nvidia set", "gpu nvidia game --exe",
            "gpu nvidia undo", "gpu nvidia changes [--json]", "gpu vrr [--json]", "gpu bar [--json]", "gpu roles [--json]", "gpu graphics [--json]" })
        {
            Assert.Contains(verb, error, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("vrr-set", error, StringComparison.Ordinal);   // the engine's own way to the set, never offered by hand
        Assert.DoesNotContain("game-set", error, StringComparison.Ordinal);  // owner decision Q-1: per game is read only, the verb is no longer offered
    }
}
