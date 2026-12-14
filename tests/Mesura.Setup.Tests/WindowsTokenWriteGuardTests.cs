using Mesura.Core.Windows;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// 1.0 P5, the Windows graphics token write in the setup component. The writer's own refusals are checked without touching the registry (it refuses before it opens a key); the rest is read
/// from the sources: the token string is written only through the engine's compare-and-set call, never as a whole value, and Auto HDR is written nowhere (OD-4). No test here writes the
/// registry of this PC.
/// </summary>
public sealed class WindowsTokenWriteGuardTests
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

    [Theory]
    [InlineData("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "x")]
    [InlineData("HKLM", RegistryTokenSetting.DirectXPath, RegistryTokenSetting.DirectXValue)]
    [InlineData("HKCU", RegistryTokenSetting.DirectXPath, @"C:\Games\game.exe")]
    [InlineData("HKCU", @"Software\Microsoft\DirectX\GraphicsSettings", "AutoHDROptOutApplicable")]
    public void The_writer_replaces_no_other_value_than_the_graphics_settings_string(string hive, string path, string name)
    {
        // The user context is unresolved, so even a check that slipped would fail before a key is opened; the location check comes first and is what is asserted.
        var writer = new WindowsWriter(new UserContext(null, "", "test"));
        var e = Assert.Throws<ArgumentException>(() => writer.ReplaceRegistryString(hive, path, name, null, "VRROptimizeEnable=1;"));
        Assert.Contains("Only the Windows graphics settings string", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_engine_calls_the_compare_and_set_write()
    {
        var callers = Sources().Where(s => s.Text.Contains("ReplaceRegistryString(", StringComparison.Ordinal)).Select(s => Path.GetFileName(s.Path)).Order(StringComparer.Ordinal).ToList();

        // The interface (WindowsConfigurator.cs declares and calls it) and its one implementation.
        Assert.Equal(["WindowsConfigurator.cs", "WindowsWriter.cs"], callers);
    }

    [Fact]
    public void Auto_hdr_is_never_written_and_its_token_is_named_only_where_it_is_read_or_refused()
    {
        var naming = Sources().Where(s => s.Text.Contains("AutoHDREnable", StringComparison.OrdinalIgnoreCase)).Select(s => Path.GetFileName(s.Path)).ToList();

        Assert.Equal(["RegistryTokens.cs"], naming); // the constant, which the catalog refuses as a token to write and the Graphics page reads
        Assert.DoesNotContain(RegistryTokenSetting.AutoHdr, RegistryTokenSetting.Allowed.Keys);
    }

    [Fact]
    public void F4_03_swap_effect_upgrade_cache_is_named_by_no_source_so_nothing_reads_it_for_a_decision_writes_or_deletes_it()
    {
        // Windows owns it (HW-W1-2: it appears on the first toggle; its purpose is unknown). The token rules carry it through untouched (Core, F4SwapEffectCacheTests); no code names it.
        var naming = Sources().Where(s => s.Text.Contains("SwapEffectUpgradeCache", StringComparison.OrdinalIgnoreCase)).Select(s => s.Path).ToList();

        Assert.Empty(naming);
    }

    [Fact]
    public void The_built_in_catalog_never_writes_the_graphics_settings_string_as_a_whole_value()
    {
        foreach (var op in WindowsCatalog.Full.Operations.Concat(WindowsCatalog.Retired.Operations))
        {
            Assert.DoesNotContain(op.Registry, r => RegistryTokenSetting.IsLocation(r.Hive, r.Path, r.Name));
        }
    }
}
