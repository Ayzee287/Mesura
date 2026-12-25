using System.Text.Json;
using System.Text.RegularExpressions;
using Mesura.Core.Profiles;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Profiles;

/// <summary>The numbers the README gives for the two levels and the catalog are the ones this build offers. Until 1.1.0 it still gave 0.6's (27 and 49) while the levels had grown to 29 and 72.</summary>
public sealed class ReadmeFactsTests
{
    private static readonly string Readme = Regex.Replace(Read("README.md"), @"\s+", " ");

    private static string Read(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mesura.slnx")))
            {
                return File.ReadAllText(Path.Combine(dir.FullName, relative));
            }
        }

        throw new InvalidOperationException("The repository root (Mesura.slnx) wasn't found above the test folder.");
    }

    [Theory]
    [InlineData("recommended-gaming")]
    [InlineData("maximum-performance")]
    public void The_readme_gives_each_levels_real_number_of_settings_in_both_languages(string id)
    {
        var entries = OptimizationProfiles.Default.ById(id)!.Entries;
        var applied = entries.Count(e => e.Role == EntryRole.Default);
        var offered = entries.Count(e => e.Role == EntryRole.Optional);

        Assert.Contains($"{applied} settings, plus {offered} offered unticked", Readme, StringComparison.Ordinal);
        Assert.Contains($"параметров: {applied}, ещё {offered} предлагаются без галочки", Readme, StringComparison.Ordinal);
    }

    [Fact]
    public void The_readme_gives_the_real_number_of_entries_and_says_how_many_of_them_mesura_writes()
    {
        var all = WindowsCatalog.Default.Operations;
        var reads = all.Count(o => o.Risk == RiskClass.Observe);
        var guides = all.Count(o => o.Risk == RiskClass.Manual);

        Assert.Contains($"has {all.Count} entries in eight groups: {all.Count - reads - guides} settings Mesura can write, {reads} it only reads and {guides} guides", Readme, StringComparison.Ordinal);
    }

    [Fact]
    public void The_testers_notes_name_the_version_they_ship_with()
    {
        var version = Regex.Match(Read("Directory.Build.props"), "<Version>(.+?)</Version>").Groups[1].Value;
        var notes = Read(Path.Combine("docs", "for-testers.md"));

        Assert.Contains($"Mesura {version}. Two things", notes, StringComparison.Ordinal);
        Assert.Contains($"Mesura {version}. От тестировщиков", notes, StringComparison.Ordinal);
    }

    /// <summary>Until 1.1.0 <c>mesura windows presets</c> listed Radeon Anti-Lag among what Maximum performance applies, while the build holds it back (OD-5).</summary>
    [Fact]
    public void Maximum_performances_description_names_a_held_back_driver_setting_only_as_held_back()
    {
        Assert.SkipUnless(WindowsCatalog.IsHeldBack("gpu.amd-anti-lag-on"), "Anti-Lag is released in this build: the description may list it.");
        var english = WindowsCatalog.Default.Presets.Single(p => p.Id == "maximum-performance").Description;
        using var ru = JsonDocument.Parse(Read(Path.Combine("src", "Mesura.App", "Localization", "catalog-ru.json")), Lenient);
        var russian = ru.RootElement.GetProperty("presets").GetProperty("maximum-performance").GetProperty("description").GetString()!;

        Assert.All(SentencesNaming("Anti-Lag", english), s => Assert.Contains("held back", s, StringComparison.Ordinal));
        Assert.All(SentencesNaming("Anti-Lag", russian), s => Assert.Contains("в Mesura пока отключены", s, StringComparison.Ordinal));
    }

    /// <summary>The rollback was seen only in the failures tried in the Sandbox: no text promises it for every failure (D-101, work package 4).</summary>
    [Fact]
    public void The_question_before_an_update_does_not_promise_the_previous_version_back()
    {
        Assert.Contains("is meant to put the previous version back", WindowText("en", "Update.RestartMessage"), StringComparison.Ordinal);
        Assert.Contains("должен вернуть прежнюю версию", WindowText("ru", "Update.RestartMessage"), StringComparison.Ordinal);
        Assert.Contains("is meant to put the previous version back", Readme, StringComparison.Ordinal);
    }

    /// <summary>Maximum performance removes apps, and Windows brings one back only from its own copy: the description's "Undo puts every value back" must not read as covering them.</summary>
    [Fact]
    public void Maximum_performances_description_says_when_a_removed_app_does_not_come_back()
    {
        var english = WindowsCatalog.Default.Presets.Single(p => p.Id == "maximum-performance").Description;
        using var ru = JsonDocument.Parse(Read(Path.Combine("src", "Mesura.App", "Localization", "catalog-ru.json")), Lenient);
        var russian = ru.RootElement.GetProperty("presets").GetProperty("maximum-performance").GetProperty("description").GetString()!;

        Assert.Contains("only if Windows still has its copy", english, StringComparison.Ordinal);
        Assert.Contains("только если у Windows осталась его копия", russian, StringComparison.Ordinal);
    }

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static string WindowText(string language, string key)
    {
        using var texts = JsonDocument.Parse(Read(Path.Combine("src", "Mesura.App", "Localization", language + ".json")), Lenient);
        return texts.RootElement.GetProperty(key).GetString()!;
    }

    private static IReadOnlyList<string> SentencesNaming(string what, string text)
    {
        var found = Regex.Split(text, @"(?<=\.)\s+").Where(s => s.Contains(what, StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(found);
        return found;
    }
}
