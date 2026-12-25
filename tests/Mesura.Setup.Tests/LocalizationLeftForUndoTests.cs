namespace Mesura.Setup.Tests;

/// <summary>
/// 1.0 F3 (F3-05 corrective): the words Activity and the recovery banner use for an interrupted record. A change left for undo (an AMD Anti-Lag or frame-rate-target write a crash
/// interrupted, its switch reading as before) is never said to be "found in place" or to "still hold the value the run wrote"; its own words say it is unfinished, that the switch
/// reads as before, that this is not the group restored, and that Undo is offered. The ordinary words are unchanged.
/// </summary>
public sealed partial class LocalizationTests
{
    private static readonly string[] LeftOnlyKeys = ["Activity.InterruptedLeftOnlyLine", "Recovery.LeftForUndoOnly", "Activity.LeftForUndoLine", "Step.LeftForUndo"];

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public void Words_for_a_change_left_for_undo_never_say_it_was_found_in_place_or_holds_the_value_written(string language)
    {
        var strings = Strings(language);
        var (inPlace, holds) = language == "en"
            ? ("were found in place", "still holds the value the run wrote")
            : ("были найдены на месте", "всё ещё имеет записанное значение");

        foreach (var key in LeftOnlyKeys.Append("Recovery.LeftForUndo"))
        {
            Assert.True(strings.ContainsKey(key), $"{language}: {key} is missing");
            Assert.DoesNotContain(inPlace, strings[key], StringComparison.Ordinal);
            Assert.DoesNotContain(holds, strings[key], StringComparison.Ordinal);
        }

        // The ordinary line still says both, as before F3-05; the mixed line says them of the other changes only.
        Assert.Contains(inPlace, strings["Activity.InterruptedLine"], StringComparison.Ordinal);
        Assert.Contains(holds, strings["Activity.InterruptedLine"], StringComparison.Ordinal);
        Assert.Contains(holds, strings["Activity.InterruptedMixedLine"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "graphics driver", "one", "other")]
    [InlineData("ru", "графического драйвера", "one", "few", "many")]
    public void Titles_of_an_interrupted_run_with_graphics_driver_changes_never_call_them_windows_settings(string language, string gpu, params string[] forms)
    {
        var strings = Strings(language);

        foreach (var key in new[] { "Activity.InterruptedGpu", "Activity.InterruptedGpuUndo" })
        {
            foreach (var form in forms)
            {
                var title = strings[$"{key}.{form}"];
                Assert.Contains(gpu, title, StringComparison.Ordinal);
                Assert.DoesNotContain("Windows", title, StringComparison.Ordinal);
                Assert.True(title.Contains("{0}", StringComparison.Ordinal) || (language == "en" && form == "one"), title);   // English "one" says "1", as the Windows titles do
            }
        }

        foreach (var key in new[] { "Activity.InterruptedMixed", "Activity.InterruptedMixedUndo" })
        {
            Assert.Contains("Windows", strings[key], StringComparison.Ordinal);   // mixed: both kinds named, neither hidden
            Assert.Contains(gpu, strings[key], StringComparison.Ordinal);
        }

        Assert.Contains("Windows", strings["Activity.WindowsApplied.one"], StringComparison.Ordinal);   // Windows-only records keep their title
    }

    [Theory]
    [InlineData("en", "graphics driver", "one", "other")]
    [InlineData("ru", "графического драйвера", "one", "few", "many")]
    public void Titles_of_a_finished_run_name_graphics_driver_changes_as_such_and_a_mixed_run_names_both(string language, string gpu, params string[] forms)
    {
        var strings = Strings(language);

        foreach (var key in new[] { "Activity.GpuApplied", "Activity.GpuReverted" })
        {
            foreach (var form in forms)
            {
                var title = strings[$"{key}.{form}"];
                Assert.Contains(gpu, title, StringComparison.Ordinal);
                Assert.DoesNotContain("Windows", title, StringComparison.Ordinal);
                Assert.True(title.Contains("{0}", StringComparison.Ordinal) || (language == "en" && form == "one"), title);
            }
        }

        foreach (var key in new[] { "Activity.MixedApplied", "Activity.MixedReverted" })
        {
            Assert.Contains("Windows", strings[key], StringComparison.Ordinal);
            Assert.Contains(gpu, strings[key], StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("en", "one", "other")]
    [InlineData("ru", "one", "few", "many")]
    public void Every_key_a_run_title_can_take_is_in_the_table_with_its_plural_forms(string language, params string[] forms)
    {
        var strings = Strings(language);

        foreach (var title in Mesura.Core.Setup.RunTitle.All)
        {
            var keys = title.Count is null ? [title.Key] : forms.Select(f => $"{title.Key}.{f}").ToArray();
            foreach (var key in keys)
            {
                Assert.True(strings.ContainsKey(key), $"{language}: {key} is missing");
            }
        }
    }

    [Fact]
    public void The_windows_titles_are_unchanged()
    {
        var en = Strings("en");
        var ru = Strings("ru");

        Assert.Equal(
            ["Changed 1 Windows setting", "Changed {0} Windows settings", "Put back 1 Windows setting", "Put back {0} Windows settings", "Tried to change 1 Windows setting", "Tried to change {0} Windows settings"],
            new[] { "Activity.WindowsApplied.one", "Activity.WindowsApplied.other", "Activity.WindowsReverted.one", "Activity.WindowsReverted.other", "Activity.WindowsTried.one", "Activity.WindowsTried.other" }.Select(k => en[k]));
        Assert.Equal(
            ["Изменён {0} параметр Windows", "Изменено {0} параметра Windows", "Изменено {0} параметров Windows", "Возвращён {0} параметр Windows", "Возвращено {0} параметра Windows", "Возвращено {0} параметров Windows"],
            new[] { "Activity.WindowsApplied.one", "Activity.WindowsApplied.few", "Activity.WindowsApplied.many", "Activity.WindowsReverted.one", "Activity.WindowsReverted.few", "Activity.WindowsReverted.many" }.Select(k => ru[k]));
    }

    [Theory]
    [InlineData("en", "Unfinished", "reads as before", "doesn't mean", "Undo is still offered")]
    [InlineData("ru", "Не завершено", "показывает прежнее значение", "не значит", "Отмена по-прежнему доступна")]
    public void The_line_for_a_change_left_for_undo_says_unfinished_switch_as_before_not_restored_and_undo_offered(string language, string unfinished, string asBefore, string notRestored, string undo)
    {
        var line = Strings(language)["Activity.LeftForUndoLine"];

        Assert.Contains(unfinished, line, StringComparison.Ordinal);
        Assert.Contains(asBefore, line, StringComparison.Ordinal);
        Assert.Contains(notRestored, line, StringComparison.Ordinal);
        Assert.Contains(undo, line, StringComparison.Ordinal);
        Assert.Contains("{0}", line, StringComparison.Ordinal);
    }
}
