using System.Text.RegularExpressions;

namespace Mesura.Setup.Tests;

/// <summary>
/// The NVIDIA profile import's routes (docs/graphics-1.0.md §8.1, 2026-12-12): NVIDIA Profile Inspector's merge-import runs from one place (NvidiaTools) and is
/// called from exactly two steps of the setup workflow — the restore of the user's own backup taken by the same run, and the import of one of Mesura's built-in
/// Base Profile files. No page, CLI verb or other code hands it a file, so Q-1 (no NVIDIA per-game write in 1.0) can't be reached through the import.
/// The import's behaviour itself is unchanged (OD-1); this pins its routes only.
/// </summary>
public sealed partial class NipImportRouteTests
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

    private static List<(string Path, string Text)> Sources() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(RepoRoot(), f), File.ReadAllText(f)))
            .ToList();

    [GeneratedRegex(@"\.MergeImport\(")]
    private static partial Regex MergeImportCall();

    [Fact]
    public void The_merge_import_switch_is_only_in_nvidia_tools_and_is_called_only_by_the_restore_and_the_built_in_profile_import()
    {
        var sources = Sources();
        Assert.True(sources.Count > 100, "the source scan found too few files");

        var switchFiles = sources.Where(s => s.Text.Contains("\"-mergeImport\"", StringComparison.Ordinal)).Select(s => s.Path).ToList();
        Assert.Equal([Path.Combine("src", "Mesura.Setup.Windows", "Nvidia", "NvidiaTools.cs")], switchFiles);

        var callers = sources.SelectMany(s => MergeImportCall().Matches(s.Text).Select(_ => s.Path)).ToList();
        var runner = Path.Combine("src", "Mesura.Setup.Windows", "Workflow", "SetupWorkflowRunner.cs");
        Assert.Equal([runner, runner], callers);

        var text = sources.Single(s => s.Path == runner).Text;
        var restore = text.IndexOf("private static (StepState, string, string?) Restore(", StringComparison.Ordinal);
        var import = text.IndexOf("private static (StepState, string, string?) ImportProfile(", StringComparison.Ordinal);
        Assert.True(restore > 0 && import > restore, "the restore and import steps weren't found in order");
        var calls = MergeImportCall().Matches(text).Select(m => m.Index).ToList();
        Assert.True(calls[0] > restore && calls[0] < import, "the first merge-import isn't in the restore step");
        Assert.True(calls[1] > import, "the second merge-import isn't in the built-in profile import step");
        Assert.Contains("NvidiaProfiles.Load(reference)", text[import..], StringComparison.Ordinal);
    }
}
