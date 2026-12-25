using Mesura.Core.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// Product quality, Phase 2: an undo says, per setting it left alone, why (from a reading). Every reason has its words in both languages and every plural form;
/// a device that isn't on the PC now, or a setting that couldn't be read, is never called "changed since"; and a run a later undo put back says so (MQ-16).
/// </summary>
public sealed partial class LocalizationTests
{
    [Theory]
    [InlineData("en", "changed since", "one", "other")]
    [InlineData("ru", "изменён", "one", "few", "many")]
    public void Every_reason_an_undo_left_a_setting_has_its_words_and_only_changed_says_changed(string language, string changed, params string[] forms)
    {
        var strings = Strings(language);

        foreach (var why in LeftReason.All)
        {
            foreach (var form in forms)
            {
                var key = $"Undo.Left.{why}.{form}";
                Assert.True(strings.ContainsKey(key), $"{language}: {key} is missing");
                Assert.True(strings[key].Contains("{0}", StringComparison.Ordinal) || (language == "en" && form == "one"), key);
                if (why is LeftReason.Gone or LeftReason.Unreadable or LeftReason.AlreadyBack)
                {
                    Assert.DoesNotContain(changed, strings[key], StringComparison.Ordinal);
                }
            }
        }

        Assert.Contains(changed, strings[$"Undo.Left.{LeftReason.Changed}.{forms[0]}"], StringComparison.Ordinal);
        Assert.True(strings.ContainsKey("Undo.NothingPutBack"));
        Assert.Contains("{0}", strings["Activity.PutBack"], StringComparison.Ordinal);
    }
}
