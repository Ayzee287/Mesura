using System.IO;
using Mesura.Setup.Windows;

namespace Mesura.App.Tests;

/// <summary>What the window says about preferences it couldn't read or save, in both languages: the file is as it was, what is in use, what isn't known, and what can be done.</summary>
[Collection(LanguageCollection.Name)]
public sealed class PreferencesNoticeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-notice-").FullName;
    private readonly SetupStore _store;

    public PreferencesNoticeTests() => _store = new SetupStore(_dir);

    public void Dispose()
    {
        Loc.Instance.Use("en");
        Directory.Delete(_dir, recursive: true);
    }

    private string FilePath => Path.Combine(_dir, "app-settings.json");

    private (PreferencesFile File, PreferencesNotice Notice) Opened()
    {
        var file = PreferencesFile.Open(_store);
        return (file, new PreferencesNotice(file, _dir, _ => { }));
    }

    [Fact]
    public void Nothing_is_said_when_the_preferences_are_fine_or_there_are_none_yet()
    {
        Assert.False(Opened().Notice.IsShown);
        File.WriteAllText(FilePath, """{ "Language": "en" }""");
        Assert.False(Opened().Notice.IsShown);
        Assert.Null(PreferencesNotice.ConfirmNote(Opened().File));
    }

    [Theory]
    [InlineData("en", "damaged", "left it exactly as it is", "aren't saved", "defaults")]
    [InlineData("ru", "повреждён", "без изменений", "не сохраняются", "по умолчанию")]
    public void A_damaged_file_is_said_to_be_untouched_with_what_is_lost_and_a_way_out(string language, string damaged, string untouched, string notSaved, string defaults)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, "{ half");
        var (file, notice) = Opened();

        Assert.True(notice.IsShown);
        Assert.Contains(damaged, notice.Title, StringComparison.Ordinal);
        Assert.All(new[] { untouched, notSaved, defaults, Loc.Get("Pref.ByHand") }, t => Assert.Contains(t, notice.Text, StringComparison.Ordinal));
        Assert.Equal((true, false, true), (notice.CanRepair, notice.CanTryAgain, notice.CanOpenFolder));
        Assert.NotNull(PreferencesNotice.ConfirmNote(file));
        Assert.NotEmpty(notice.Technical);

        notice.Repair.Execute(null);

        Assert.True(notice.IsDone);
        Assert.Contains(Path.GetFileName(Assert.Single(Directory.GetFiles(_dir, "app-settings.unreadable-*"))), notice.Text, StringComparison.Ordinal);
        notice.Close.Execute(null);
        Assert.False(notice.IsShown);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public void A_value_that_could_not_be_read_is_named_in_the_users_words(string language)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, """{ "Language": "ru", "RestorePointBeforeChanges": 7 }""");
        var (_, notice) = Opened();

        Assert.Contains(Loc.Get("Pref.Name.RestorePoint"), notice.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Loc.Get("Pref.Name.Nvidia"), notice.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("RestorePointBeforeChanges", notice.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public void A_held_file_offers_another_try_and_then_says_a_restart_brings_the_preferences_back(string language)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, """{ "Language": "ru", "UpdateChannel": "preview" }""");
        PreferencesNotice notice;
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            notice = Opened().Notice;
            Assert.Equal(Loc.Get("Pref.HeldTitle"), notice.Title);
            Assert.Equal((false, true), (notice.CanRepair, notice.CanTryAgain));
            notice.TryAgain.Execute(null);
            Assert.Equal(Loc.Get("Pref.StillNot"), notice.Note);
        }

        notice.TryAgain.Execute(null);

        Assert.Equal(Loc.Get("Pref.RestartTitle"), notice.Title);
        Assert.False(notice.CanTryAgain);
    }

    /// <summary>The user took the damaged file away: there is nothing in it any more to "hold something else", and the notice must not say so.</summary>
    [Theory]
    [InlineData("en", "no longer there")]
    [InlineData("ru", "больше нет")]
    public void An_unread_file_that_is_gone_is_said_to_be_gone(string language, string gone)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, "{ half");
        var (file, notice) = Opened();
        File.Delete(FilePath);

        file.Values.Language = "ru";
        Assert.NotNull(file.Save());

        Assert.Equal(PreferencesState.Restart, file.State);
        Assert.Contains(gone, notice.Text, StringComparison.Ordinal);
        Assert.False(File.Exists(FilePath));
    }

    /// <summary>Deleting the file used to reset Mesura. The values now come back from the copy, which the user is told, with how to start anew.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public void Preferences_that_came_back_from_the_copy_are_said_to_have(string language)
    {
        File.WriteAllText(FilePath, """{ "Language": "ru", "UpdateChannel": "preview" }""");
        _ = Opened();
        File.Delete(FilePath);
        var (file, notice) = Opened();
        Loc.Instance.Use(language);

        Assert.True(notice.IsShown);
        // Both files are named: the first save, which the update check is enough for, writes app-settings.json again.
        Assert.Contains("app-settings.last-good.json", notice.Text, StringComparison.Ordinal);
        Assert.Equal(2, notice.Text.Split("app-settings.").Length - 1);
        Assert.Contains("app-settings.json", notice.Text, StringComparison.Ordinal);
        Assert.True(notice.CanOpenFolder);
        file.Values.Outcome = "recommended-gaming";
        Assert.Null(file.Save());
        Assert.True(notice.IsShown); // a save in the background doesn't take the news away before it was read

        notice.Close.Execute(null);
        Assert.False(notice.IsShown);
        Assert.False(Opened().Notice.IsShown);
    }

    private string CopyPath => Path.Combine(_dir, "app-settings.last-good.json");

    private FileStream HoldCopy() => new(CopyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    /// <summary>The file was read and is damaged; what another program holds is the copy. Saying "the file is in use" would send the user to the wrong one.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public void A_damaged_file_with_a_held_copy_names_the_copy_as_the_one_in_use(string language)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, "{ half");
        File.WriteAllText(CopyPath, "{}");
        using var hold = HoldCopy();
        var (_, notice) = Opened();

        Assert.True(notice.CanTryAgain);
        Assert.Contains("app-settings.last-good.json", notice.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Loc.Get("Pref.Held"), notice.Text, StringComparison.Ordinal);
    }

    /// <summary>There is no file; the damaged copy is held for a moment while something saves. The notice must not begin to speak of a file that is there.</summary>
    [Fact]
    public void A_gone_file_whose_damaged_copy_is_held_later_isnt_said_to_be_there()
    {
        File.WriteAllText(CopyPath, "{ half");
        var (file, notice) = Opened();
        using (HoldCopy())
        {
            Assert.NotNull(file.Save());
            Assert.Equal(PreferencesState.Held, file.State);
            Assert.StartsWith(Loc.Get("Pref.HeldCopy"), notice.Text, StringComparison.Ordinal);
        }
    }

    /// <summary>"Your saved preferences can be read again" is said only when they can: a copy that turned out damaged, or that is gone too, leaves the repair.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_restart_is_not_promised_to_bring_back_what_cannot_be_read(bool fileThere, bool copyThere)
    {
        if (fileThere)
        {
            File.WriteAllText(FilePath, "{ half");
        }

        File.WriteAllText(CopyPath, "{ half too");
        PreferencesFile file;
        PreferencesNotice notice;
        using (HoldCopy())
        {
            (file, notice) = Opened();
            Assert.Equal(PreferencesState.Held, file.State);
        }

        if (!copyThere)
        {
            File.Delete(CopyPath);
        }

        notice.TryAgain.Execute(null);

        Assert.Equal((PreferencesState.Damaged, true), (file.State, notice.CanRepair));
        Assert.StartsWith(Loc.Get(fileThere ? "Pref.Damaged" : "Pref.DamagedCopy"), notice.Text, StringComparison.Ordinal);
        Assert.Contains(Loc.Get("Pref.InUseDefaults"), notice.Text, StringComparison.Ordinal);
        notice.Repair.Execute(null);
        Assert.True(notice.IsDone);
        Assert.Equal(PreferencesState.Loaded, Opened().File.State);
    }

    [Fact]
    public void Damage_after_a_repair_speaks_of_the_file_and_not_of_the_copy()
    {
        File.WriteAllText(CopyPath, "{ half");
        var (file, notice) = Opened();
        Assert.StartsWith(Loc.Get("Pref.DamagedCopy"), notice.Text, StringComparison.Ordinal);
        notice.Repair.Execute(null);
        File.WriteAllText(FilePath, "{ half");
        file.Values.Language = "ru";
        Assert.NotNull(file.Save());

        Assert.StartsWith(Loc.Get("Pref.Damaged"), notice.Text, StringComparison.Ordinal);
    }

    /// <summary>Reading works and writing doesn't (a read-only file): trying again can't help by itself, so the notice says what to look at and opens the folder.</summary>
    [Theory]
    [InlineData("en", "read-only")]
    [InlineData("ru", "только для чтения")]
    public void A_file_that_cannot_be_written_says_what_to_check(string language, string check)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, "{}");
        File.SetAttributes(FilePath, FileAttributes.ReadOnly);
        try
        {
            var (file, notice) = Opened();
            file.Values.Language = "ru";
            Assert.NotNull(file.Save());
            Assert.Equal((true, true), (notice.CanTryAgain, notice.CanOpenFolder));
            Assert.Contains(check, notice.Text, StringComparison.Ordinal);
            Assert.Equal("{}", File.ReadAllText(FilePath));
        }
        finally
        {
            File.SetAttributes(FilePath, FileAttributes.Normal);
        }
    }

    /// <summary>A repair that can't be written keeps the damaged file once, however often it is tried, and says what to check.</summary>
    [Fact]
    public void A_repair_that_cannot_be_written_doesnt_pile_up_copies()
    {
        File.WriteAllText(FilePath, "{ half");
        File.SetAttributes(FilePath, FileAttributes.ReadOnly);
        try
        {
            var (_, notice) = Opened();
            notice.Repair.Execute(null);
            Thread.Sleep(5);
            notice.Repair.Execute(null);

            Assert.True(notice.CanRepair);
            Assert.StartsWith(Loc.Get("Pref.RepairFailed"), notice.Text, StringComparison.Ordinal);
            Assert.Contains("read-only", notice.Text, StringComparison.Ordinal);
            Assert.Single(Directory.GetFiles(_dir, "app-settings.unreadable-*"));
        }
        finally
        {
            File.SetAttributes(FilePath, FileAttributes.Normal);
        }
    }

    /// <summary>The copy gave every value, and another program holds it when Repair is pressed: the text says that the copy is what stands in the way.</summary>
    [Fact]
    public void A_repair_the_held_copy_stops_says_so()
    {
        File.WriteAllText(CopyPath, "{}");
        File.WriteAllText(FilePath, "{ half");
        var (file, notice) = Opened();
        using var hold = HoldCopy();
        notice.Repair.Execute(null);

        Assert.Equal((PreferencesState.Damaged, true), (file.State, notice.CanRepair));
        Assert.Contains(Loc.Get("Pref.HeldDamaged"), notice.Text, StringComparison.Ordinal);
    }

    /// <summary>"That didn't work yet" is about the button just pressed; when the state changes by itself it goes.</summary>
    [Fact]
    public void The_note_of_a_failed_try_goes_when_the_state_changes()
    {
        File.WriteAllText(FilePath, """{ "Language": "ru" }""");
        PreferencesFile file;
        PreferencesNotice notice;
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            (file, notice) = Opened();
            notice.TryAgain.Execute(null);
            Assert.Equal(Loc.Get("Pref.StillNot"), notice.Note);
        }

        Assert.NotNull(file.Save());

        Assert.Equal((PreferencesState.Restart, ""), (file.State, notice.Note));
    }

    /// <summary>A saved setup says what it lacks because of unread preferences, and nothing it has.</summary>
    [Theory]
    [InlineData("en", "Outcome", false, true, true, false)]
    [InlineData("ru", "Outcome", false, true, true, false)]
    [InlineData("en", "NvidiaConfig", true, false, false, true)]
    [InlineData("ru", "NvidiaConfig", true, false, false, true)]
    [InlineData("en", "both", false, false, true, true)]
    [InlineData("en", "both", true, false, false, true)]  // a level applied since is in the setup
    [InlineData("en", "none", false, false, false, false)]
    public void A_saved_setup_names_only_what_it_really_lacks(string language, string unread, bool hasLevel, bool hasNvidia, bool saysLevel, bool saysNvidia)
    {
        Loc.Instance.Use(language);
        File.WriteAllText(FilePath, unread switch
        {
            "Outcome" => """{ "Outcome": 5 }""",
            "NvidiaConfig" => """{ "NvidiaConfig": 5 }""",
            "both" => "{ half",
            _ => "{}",
        });

        var text = ProfilesViewModel.UnreadChoices(Opened().File, hasLevel, hasNvidia, hasNvidiaCard: true) ?? "";

        Assert.Equal((saysLevel, saysNvidia), (text.Contains(Loc.Get("Profiles.UnreadLevel"), StringComparison.Ordinal), text.Contains(Loc.Get("Profiles.UnreadNvidia"), StringComparison.Ordinal)));
        Assert.Equal(saysLevel || saysNvidia, text.Length > 0);
        Assert.DoesNotContain(Loc.Get("Profiles.UnreadNvidia"), ProfilesViewModel.UnreadChoices(Opened().File, hasLevel, hasNvidia, hasNvidiaCard: false) ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void Every_preference_has_a_name_a_user_knows()
    {
        File.WriteAllText(FilePath, "{ half");
        var (file, _) = Opened();
        var named = typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Where(p => p.CanWrite).Select(p => p.Name).ToHashSet();
        Assert.Equal(named.Order(StringComparer.Ordinal), file.Unknown.Order(StringComparer.Ordinal));
        foreach (var name in named)
        {
            Assert.Contains(PreferencesNotice.Labels, l => l.Names.Contains(name));
        }
    }
}
