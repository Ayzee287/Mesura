using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// Product quality S-03: how bcdedit's answer becomes a value. The sample output below is written for the test (the layout of <c>bcdedit /enum {current}</c>), not
/// captured from a PC; the Russian word stands for any boolean printed in a display language other than English, which is not observed on a real Russian Windows here.
/// </summary>
public sealed class BcdReadingTests
{
    private const string Output = "\r\nWindows Boot Loader\r\n-------------------\r\nidentifier              {current}\r\ndevice                  partition=C:\r\n" +
        "description             Windows 11\r\nuseplatformclock        Yes\r\ntscsyncpolicy           Enhanced\r\ndisabledynamictick      Да\r\n" +
        "hypervisorlaunchtype    Off\r\n";

    [Fact]
    public void The_listed_elements_are_read_by_name_and_headings_and_rules_are_skipped()
    {
        var elements = SystemTools.ParseBcdOutput(Output);

        Assert.Equal("Yes", elements["useplatformclock"]);
        Assert.Equal("{current}", elements["identifier"]);
        Assert.DoesNotContain(elements.Keys, k => k.StartsWith('-') || k.StartsWith("windows boot", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("useplatformclock", "Yes", "yes")]
    [InlineData("tscsyncpolicy", "Enhanced", "enhanced")]
    [InlineData("hypervisorlaunchtype", "Off", "off")]
    [InlineData("useplatformtick", null, "absent")]      // not listed: Windows' default
    [InlineData("disabledynamictick", "Да", null)]       // a word Mesura doesn't read: unknown, never translated or guessed
    [InlineData("useplatformclock", "maybe", null)]
    public void A_value_is_one_Mesura_can_give_back_absent_or_unknown(string name, string? raw, string? expected)
    {
        Assert.Equal(expected, SystemTools.BcdValue(name, raw));
    }

    /// <summary>
    /// Validation Gate 1 (S-03): "absent" means Windows' default, so it may only come from a listing Mesura recognised. An answer that is not one (no output, a
    /// message, a layout without the identifier line) makes every element unknown, never "absent".
    /// </summary>
    [Theory]
    [InlineData(0, "")]                                                                                     // no output
    [InlineData(0, "The boot configuration data store could not be opened.\r\n")]                         // a message, not a listing
    [InlineData(0, "\r\nWindows Boot Loader\r\n-------------------\r\ndescription             Windows 11\r\nuseplatformclock        Yes\r\n")] // no identifier line
    [InlineData(1, Output)]                                                                                 // bcdedit failed (no rights: exit 1)
    [InlineData(-1, "")]                                                                                    // bcdedit could not be started
    public void An_answer_that_is_not_a_listing_Mesura_recognises_is_unknown_never_absent(int exitCode, string output)
    {
        Assert.Null(SystemTools.BcdElements(exitCode, output));
    }

    [Fact]
    public void A_recognised_listing_reads_an_unlisted_element_as_absent()
    {
        var elements = SystemTools.BcdElements(0, Output);

        Assert.NotNull(elements);
        Assert.False(elements.ContainsKey("useplatformtick"));
        Assert.Equal("absent", SystemTools.BcdValue("useplatformtick", null));
    }

    /// <summary>
    /// On Russian Windows bcdedit prints the heading and the identifier label in Russian (ru-RU bcdedit.exe.mui: "Загрузка Windows", message 0x01001024
    /// "идентификатор           %1"), while element names and Yes/No are text inside bcdedit.exe, not language resources. Such a listing must still be read:
    /// requiring the English label made every BCD operation "couldn't check" on Russian Windows. The sample is built from those resources, not captured from a
    /// Russian desktop.
    /// </summary>
    [Fact]
    public void A_listing_whose_identifier_label_is_in_the_display_language_is_still_read()
    {
        const string russian = "\r\nЗагрузка Windows\r\n-------------------\r\nидентификатор           {current}\r\ndescription             Windows 11\r\n" +
            "useplatformclock        Yes\r\nhypervisorlaunchtype    Auto\r\n";

        var elements = SystemTools.BcdElements(0, russian);

        Assert.NotNull(elements);
        Assert.Equal("Yes", elements["useplatformclock"]);
        Assert.Equal("Auto", elements["hypervisorlaunchtype"]);
        Assert.False(elements.ContainsKey("disabledynamictick"));
    }
}
