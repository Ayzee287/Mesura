using System.Text.RegularExpressions;

namespace Mesura.Setup.Tests;

/// <summary>
/// The guard on GPU driver writes (1.0 P2, research 06-G.7, 12 §4.2 A6). The banned-API analyzer can't see a call through a function pointer, so the sources are read: NVIDIA's DRS write calls
/// (<c>SetSetting</c>, <c>DeleteProfileSetting</c>, <c>SaveSettings</c>) may appear only in the setup component's writers (none exists yet: P3 adds one); the calls that create or delete profiles and
/// applications or reset a profile (OD-1, OD-2) appear nowhere; and ADLX's setter calls (a <c>SetEnabled</c> through a vtable slot) appear only in the AMD writer.
/// </summary>
public sealed partial class GpuWriteGuardTests
{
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

    private static IEnumerable<(string Path, string Text)> Sources() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(RepoRoot(), f), File.ReadAllText(f)));

    private static readonly string[] DrsWrites = ["577dd202", "e4a26362", "fcbc7e14"];   // NvAPI_DRS_SetSetting, _DeleteProfileSetting, _SaveSettings

    private static readonly string[] NeverAnywhere =
    [
        "cc176068", "4347a9de", "17093206", "c5ea85a1",   // NvAPI_DRS_CreateProfile, _CreateApplication, _DeleteProfile, _DeleteApplicationEx (OD-2: Mesura never creates or deletes them)
        "fa5f6134", "5927b094",                           // NvAPI_DRS_RestoreProfileDefault, _RestoreAllDefaults (OD-1: an undo never resets a profile)
    ];

    [Fact]
    public void Nvidia_drs_write_ids_appear_only_in_setup_writers_and_profile_creation_and_reset_ids_nowhere()
    {
        var sources = Sources().ToList();
        Assert.True(sources.Count > 100, "the source scan found too few files");
        foreach (var (path, text) in sources)
        {
            foreach (var id in NeverAnywhere)
            {
                Assert.False(text.Contains(id, StringComparison.OrdinalIgnoreCase), $"{path} names NVAPI id 0x{id}, which Mesura never calls");
            }

            foreach (var id in DrsWrites.Where(id => text.Contains(id, StringComparison.OrdinalIgnoreCase)))
            {
                Assert.True(path.StartsWith(Path.Combine("src", "Mesura.Setup.Windows"), StringComparison.OrdinalIgnoreCase) && path.Contains("Writer", StringComparison.Ordinal),
                    $"{path} names the DRS write 0x{id} outside a setup writer");
            }
        }
    }

    // 1.0 F2 (F2-03): the read functions that find a program's existing profile. Only the NVIDIA writer looks profiles up; nothing else in the product names them.
    private static readonly string[] ProfileLookups = ["eee566b2", "7e4a9a0b", "61cd6fd6", "7fa2173a"]; // FindApplicationByName, FindProfileByName, GetProfileInfo, EnumApplications

    [Fact]
    public void Per_game_profile_lookups_appear_only_in_the_nvidia_writer()
    {
        var namers = Sources().Where(s => ProfileLookups.Any(id => s.Text.Contains(id, StringComparison.OrdinalIgnoreCase))).Select(s => Path.GetFileName(s.Path)).ToList();

        Assert.Equal(["NvidiaDrsWriter.cs"], namers);
    }

    [Fact]
    public void The_per_game_write_is_withdrawn_from_the_product_and_game_set_refuses_before_any_driver_writer()
    {
        // Owner decision Q-1 (with OD-6): per game is read only. No source calls or defines a per-game write any more: the boundary is the writer itself, not a switch or a parser.
        Assert.DoesNotContain(Sources(), s => s.Text.Contains("ApplyGame(", StringComparison.Ordinal) || s.Text.Contains("PreviewGame(", StringComparison.Ordinal)
            || s.Text.Contains("RunNvidiaGameSet", StringComparison.Ordinal));

        // The command answers before anything else in RunNvidia: no NVAPI, no write lock, no store, no writer.
        var cli = Sources().Single(s => s.Path.EndsWith(Path.Combine("Setup", "GpuCli.cs"), StringComparison.OrdinalIgnoreCase)).Text;
        var body = cli[cli.IndexOf("private static int RunNvidia(string[] rest)", StringComparison.Ordinal)..];
        var refusal = body.IndexOf("rest[0].Equals(\"game-set\", StringComparison.OrdinalIgnoreCase)", StringComparison.Ordinal);
        Assert.True(refusal > 0, "RunNvidia must answer game-set itself");
        var answer = body[refusal..body.IndexOf("return 2;", refusal, StringComparison.Ordinal)];
        Assert.Contains("owner decision Q-1", answer, StringComparison.Ordinal);
        var code = string.Join('\n', answer.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));   // the statements, not the comment that explains them
        Assert.DoesNotContain("Writer", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Drs", code, StringComparison.Ordinal);
        Assert.DoesNotContain("WriteLock", code, StringComparison.Ordinal);
        Assert.DoesNotContain("SetupStore", code, StringComparison.Ordinal);
        Assert.Contains("Console.Error.WriteLine", code, StringComparison.Ordinal);
        Assert.True(refusal < body.IndexOf("RunNvidiaChange(rest)", StringComparison.Ordinal), "game-set is answered before any change path");
        Assert.DoesNotContain("\"game-set\" =>", cli, StringComparison.Ordinal);
        Assert.DoesNotContain("or \"game-set\"", cli, StringComparison.Ordinal);   // not reachable as a change verb, nor under the write lock
    }

    [Fact]
    public void Every_amd_write_is_held_back_in_the_command_line_before_the_changer_is_asked_and_again_in_the_changer()
    {
        // F5-02 (owner decision D1): two checks of the same rule (GraphicsValidation.AmdWriteHeldBack / CommandLineWriteHeldBack): the command line, then the shipped changer itself.
        var cli = Sources().Single(s => s.Path.EndsWith(Path.Combine("Setup", "GpuCli.cs"), StringComparison.OrdinalIgnoreCase)).Text;
        var held = cli.IndexOf("HeldBack(\"amd\", args[1].ToLowerInvariant())", StringComparison.Ordinal);
        var write = cli.IndexOf("changer.Apply(change, changeId)", StringComparison.Ordinal);
        Assert.True(held > 0 && write > held, "gpu amd set must check the hold-back before the changer writes");

        var changer = Sources().Single(s => s.Path.EndsWith("AmdGpuChanger.cs", StringComparison.OrdinalIgnoreCase)).Text;
        Assert.Contains("GpuRoleReader.Read, GraphicsValidation.AmdWriteHeldBack)", changer, StringComparison.Ordinal);   // the one public (production) constructor passes the rule
        var apply = changer[changer.IndexOf("public AmdChangeOutcome Apply(", StringComparison.Ordinal)..];
        var check = apply.IndexOf("_heldBack?.Invoke(change.Feature)", StringComparison.Ordinal);
        Assert.True(check > 0 && check < apply.IndexOf("_entry()", StringComparison.Ordinal) && check < apply.IndexOf("WriteGpuChange(", StringComparison.Ordinal),
            "the changer refuses before ADLX is loaded and before a record is kept");
    }

    [Fact]
    public void Adlx_setters_are_called_only_by_the_amd_writer()
    {
        // A setter is called through a slot with an argument after the object pointer, the form only SetEnabled has among the calls Mesura makes: (nint, byte) -> int.
        var callers = Sources().Where(s => SetterCall().IsMatch(s.Text)).Select(s => Path.GetFileName(s.Path)).ToList();

        Assert.Equal(["AmdGpuChanger.cs"], callers);
    }

    // SetEnabled(adlx_bool) and, since 1.0 P4, the frame rate target's SetFPS(adlx_int): the two ADLX setter forms Mesura calls.
    [GeneratedRegex(@"delegate\*\s*unmanaged\[Stdcall\]<nint,\s*(byte|int),\s*int>")]
    private static partial Regex SetterCall();
}
