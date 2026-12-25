using System.IO;
using System.Text;
using System.Text.Json;
using Mesura.Setup.Windows;

namespace Mesura.App.Tests;

/// <summary>
/// Mesura's own preferences file when it is missing, damaged, held by another program, or can't be written (2026-12-25). Real files in a temporary folder, and every "left as it is" is a
/// comparison of bytes. In Candidate E a file that couldn't be read gave the defaults, and the next save wrote them over the user's preferences.
/// </summary>
public sealed class PreferencesFileTests : IDisposable
{
    /// <summary>A file as a user of several months has it, one property of a newer Mesura included.</summary>
    private const string Mine = """
        {
          "Language": "ru",
          "StartupMode": "normal",
          "ElevateAtStart": false,
          "RestorePointBeforeChanges": false,
          "UpdateChannel": "preview",
          "CheckForUpdates": false,
          "UpdateHighestSequencePreview": 41,
          "SavedConfiguration": "D:\\mine.json",
          "ConfigureAfterInstall": "none",
          "ProfileGroupsOff": [ "telemetry", "cpu" ],
          "FromANewerMesura": { "kept": [ 1, 2 ] }
        }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-preferences-").FullName;
    private readonly SetupStore _store;

    public PreferencesFileTests() => _store = new SetupStore(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FilePath => Path.Combine(_dir, "app-settings.json");

    private string CopyPath => Path.Combine(_dir, "app-settings.last-good.json");

    private byte[] OnDisk => File.ReadAllBytes(FilePath);

    private JsonElement Saved => JsonDocument.Parse(OnDisk).RootElement;

    private byte[] Put(string text) => Put(Encoding.UTF8.GetBytes(text));

    private byte[] Put(byte[] bytes)
    {
        File.WriteAllBytes(FilePath, bytes);
        return bytes;
    }

    private string[] KeptBeside => Directory.GetFiles(_dir, "app-settings.unreadable-*.json");

    /// <summary>Another program with the file open and no sharing: nobody else can read or replace it.</summary>
    private FileStream Hold() => new(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    private PreferencesFile Open() => PreferencesFile.Open(_store);

    // ---- a first start ------------------------------------------------------------------------------------------------------

    [Fact]
    public void No_file_is_a_first_start_with_the_defaults_and_nothing_is_written_until_something_is_chosen()
    {
        var preferences = Open();

        Assert.Equal((PreferencesState.Loaded, null), (preferences.State, preferences.Problem));
        Assert.Empty(preferences.Unknown);
        Assert.Equal("stable", preferences.Values.UpdateChannel);
        Assert.Empty(Directory.GetFiles(_dir));

        preferences.Values.Language = "ru";
        Assert.Null(preferences.Save());
        Assert.Equal("ru", Open().Values.Language);
    }

    [Fact]
    public void A_good_file_is_read_and_a_save_changes_only_what_was_changed()
    {
        Put(Mine);
        var preferences = Open();
        Assert.Equal(PreferencesState.Loaded, preferences.State);

        preferences.Values.UpdateChannel = "stable";
        Assert.Null(preferences.Save());

        Assert.Equal("stable", Saved.GetProperty("UpdateChannel").GetString());
        Assert.Equal("D:\\mine.json", Saved.GetProperty("SavedConfiguration").GetString());
        Assert.Equal(2, Saved.GetProperty("FromANewerMesura").GetProperty("kept").GetArrayLength());
        Assert.Equal(OnDisk, File.ReadAllBytes(CopyPath));
    }

    [Fact]
    public void A_save_with_nothing_changed_writes_nothing()
    {
        var before = Put(Mine);
        Assert.Null(Open().Save());
        Assert.Equal(before, OnDisk);
    }

    /// <summary>A second Mesura (another session of the same user) saved something in between: that stays, and only what this one changed is written.</summary>
    [Fact]
    public void What_another_Mesura_saved_meanwhile_stays()
    {
        Put(Mine);
        var one = Open();
        var other = Open();
        other.Values.RestorePointBeforeChanges = true;
        Assert.Null(other.Save());

        one.Values.Language = "en";
        Assert.Null(one.Save());

        Assert.True(Saved.GetProperty("RestorePointBeforeChanges").GetBoolean());
        Assert.Equal("en", Saved.GetProperty("Language").GetString());
    }

    // ---- damaged ------------------------------------------------------------------------------------------------------------

    /// <summary>What a damaged file looks like: cut off, zeroed by a power cut, empty, other JSON, bytes that aren't text.</summary>
    public static TheoryData<string> Unreadable => new(
        Convert.ToBase64String(Encoding.UTF8.GetBytes(Mine[..120])),
        Convert.ToBase64String(new byte[512]),
        "",
        Convert.ToBase64String("null"u8.ToArray()),
        Convert.ToBase64String("[1, 2]"u8.ToArray()),
        Convert.ToBase64String("{ \"\\ud83d\": 1, \"Language\": \"ru\" }"u8.ToArray()),
        Convert.ToBase64String([.. "{ \"Language\": \""u8, 0xFF, 0xFE, 0xC3, .. "\" }"u8]));

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void A_file_that_cannot_be_read_at_all_is_never_written_over_and_never_passes_for_the_defaults(string base64)
    {
        var before = Put(Convert.FromBase64String(base64));

        var preferences = Open();
        Assert.Equal(PreferencesState.Damaged, preferences.State);
        Assert.NotNull(preferences.Problem);
        Assert.Contains(nameof(AppSettings.Language), preferences.Unknown);
        Assert.False(preferences.Knows(nameof(AppSettings.UpdateChannel)));

        // Everything the window saves on its own or for a click: refused, and the bytes stay.
        preferences.Values.Language = "en";
        preferences.Values.LastUpdateCheckUtc = "2026-12-25T10:00:00Z";
        Assert.NotNull(preferences.Save());
        Assert.NotNull(preferences.TryAgain());
        Assert.Equal(before, OnDisk);
        Assert.False(File.Exists(CopyPath));

        // The next start sees the same file.
        Assert.Equal(PreferencesState.Damaged, Open().State);
        Assert.Equal(before, OnDisk);
    }

    [Fact]
    public void One_value_that_makes_no_sense_costs_only_itself_and_the_file_stays_until_it_is_repaired()
    {
        var before = Put(Mine.Replace("\"CheckForUpdates\": false", "\"CheckForUpdates\": \"maybe\"", StringComparison.Ordinal));

        var preferences = Open();

        Assert.Equal(PreferencesState.Damaged, preferences.State);
        Assert.Equal([nameof(AppSettings.CheckForUpdates)], preferences.Unknown);
        Assert.Equal("ru", preferences.Values.Language);
        Assert.Equal(["telemetry", "cpu"], preferences.Values.ProfileGroupsOff);
        preferences.Values.Outcome = "maximum-performance";
        Assert.NotNull(preferences.Save());
        Assert.Equal(before, OnDisk);
    }

    [Fact]
    public void The_last_good_copy_gives_the_values_back_when_the_file_is_damaged()
    {
        Put(Mine);
        _ = Open();
        var before = Put("{ \"Language\": ");

        var preferences = Open();

        Assert.Equal(PreferencesState.Damaged, preferences.State);
        Assert.True(preferences.FromCopy);
        Assert.Empty(preferences.Unknown);
        Assert.Equal(("ru", "preview", 41L, false), (preferences.Values.Language, preferences.Values.UpdateChannel, preferences.Values.UpdateHighestSequencePreview, preferences.Values.CheckForUpdates));
        Assert.Equal(before, OnDisk);
    }

    [Fact]
    public void Repair_keeps_the_damaged_file_byte_for_byte_and_saves_the_values_in_use()
    {
        Put(Mine);
        _ = Open();
        var before = Put(Mine[..200]);
        var preferences = Open();
        preferences.Values.Outcome = "maximum-performance"; // chosen while nothing could be saved

        Assert.Null(preferences.Repair(out var keptAs));

        Assert.Equal(before, File.ReadAllBytes(keptAs!));
        Assert.Equal([keptAs!], KeptBeside);
        Assert.Equal(PreferencesState.Loaded, preferences.State);
        var again = Open();
        Assert.Equal((PreferencesState.Loaded, "ru", "maximum-performance", "D:\\mine.json"), (again.State, again.Values.Language, again.Values.Outcome, again.Values.SavedConfiguration));
        Assert.Equal(2, Saved.GetProperty("FromANewerMesura").GetProperty("kept").GetArrayLength());
    }

    [Fact]
    public void Repair_that_cannot_keep_the_damaged_file_changes_nothing()
    {
        var before = Put("{ half");
        var preferences = Open();

        // The new file can't take the old one's place: it is open in a program that lets others read it.
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.NotNull(preferences.Repair(out _));
        }

        Assert.Equal((PreferencesState.Damaged, true), (preferences.State, preferences.NotSaved));
        Assert.Equal(before, OnDisk);
        Assert.All(KeptBeside, k => Assert.Equal(before, File.ReadAllBytes(k)));
        Assert.Null(preferences.Repair(out _));
        Assert.Equal(PreferencesState.Loaded, Open().State);
    }

    /// <summary>The user mended the file by hand while the window was open with the defaults: the window's values must not go over it.</summary>
    [Fact]
    public void A_file_mended_by_hand_is_not_written_over_by_a_window_that_never_read_it()
    {
        Put("{ half");
        var preferences = Open();
        preferences.Values.ProfileGroupsOff = ["power"];
        var mended = Put(Mine);

        Assert.NotNull(preferences.Repair(out var keptAs));

        Assert.Null(keptAs);
        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.NotNull(preferences.Save());
        Assert.Equal(mended, OnDisk);
        Assert.Equal(["telemetry", "cpu"], Open().Values.ProfileGroupsOff);
    }

    // ---- held by another program ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_file_another_program_holds_is_not_missing_and_is_there_unchanged_at_the_next_start()
    {
        var before = Put(Mine);
        using (Hold())
        {
            var preferences = Open();
            Assert.Equal(PreferencesState.Held, preferences.State);
            Assert.False(preferences.Knows(nameof(AppSettings.StartupMode)));
            preferences.Values.Language = "en";
            Assert.NotNull(preferences.Save());
        }

        Assert.Equal(before, OnDisk);
        var next = Open();
        Assert.Equal((PreferencesState.Loaded, "ru", "normal"), (next.State, next.Values.Language, next.Values.StartupMode));
    }

    /// <summary>The program let go while the window was open with the defaults: what it shows was never the user's, so nothing of it goes over the file, before or after the restart.</summary>
    [Fact]
    public void A_window_that_opened_with_the_defaults_saves_none_of_them_once_the_file_can_be_read()
    {
        var before = Put(Mine);
        PreferencesFile preferences;
        using (Hold())
        {
            preferences = Open();
        }

        preferences.Values.ProfileGroupsOff = null;
        preferences.Values.LastUpdateCheckUtc = "2026-12-25T10:00:00Z";
        Assert.NotNull(preferences.Save());

        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.Equal(before, OnDisk);
    }

    /// <summary>With the last good copy the window has the user's values, so it goes on where it was as soon as the file is free, with what was changed meanwhile.</summary>
    [Fact]
    public void With_a_good_copy_a_held_file_costs_nothing_and_the_changes_are_saved_when_it_is_free()
    {
        Put(Mine);
        _ = Open();
        PreferencesFile preferences;
        using (Hold())
        {
            preferences = Open();
            Assert.Equal((PreferencesState.Held, "ru", true), (preferences.State, preferences.Values.Language, preferences.FromCopy));
            preferences.Values.Language = "en";
            Assert.NotNull(preferences.Save());
        }

        Assert.Null(preferences.TryAgain());

        Assert.Equal((PreferencesState.Loaded, false), (preferences.State, preferences.FromCopy));
        Assert.Equal("en", Saved.GetProperty("Language").GetString());
        Assert.Equal("preview", Saved.GetProperty("UpdateChannel").GetString());
    }

    /// <summary>The copy is older than the file (a 1.0 used in between keeps none): the file's own values win, and this window doesn't write over them.</summary>
    [Fact]
    public void A_copy_older_than_the_held_file_never_replaces_what_the_file_holds()
    {
        Put(Mine);
        _ = Open();
        var newer = Put(Mine.Replace("41", "57", StringComparison.Ordinal));
        PreferencesFile preferences;
        using (Hold())
        {
            preferences = Open();
        }

        preferences.Values.Language = "en";
        Assert.NotNull(preferences.Save());

        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.Equal(newer, OnDisk);
        Assert.Equal(57, Open().Values.UpdateHighestSequencePreview);
    }

    /// <summary>A file held for a moment (a backup, an antivirus) is simply read.</summary>
    [Fact]
    public async Task A_file_held_for_a_moment_at_start_is_read()
    {
        Put(Mine);
        var held = Hold();
        var let = Task.Run(async () =>
        {
            await Task.Delay(300, TestContext.Current.CancellationToken);
            await held.DisposeAsync();
        }, TestContext.Current.CancellationToken);

        Assert.Equal((PreferencesState.Loaded, "ru"), (Open().State, Open().Values.Language));
        await let;
    }

    // ---- a save that fails ---------------------------------------------------------------------------------------------------

    /// <summary>The file can be read and not replaced: it stays whole as it was, the user is told, and the change is saved by the next try.</summary>
    [Fact]
    public void A_save_that_fails_leaves_the_file_whole_and_can_be_tried_again()
    {
        Put(Mine);
        var preferences = Open();
        var before = OnDisk;
        preferences.Values.Language = "en";
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.NotNull(preferences.Save());
        }

        Assert.Equal((PreferencesState.Loaded, true), (preferences.State, preferences.NotSaved));
        Assert.Equal(before, OnDisk);
        Assert.Empty(Directory.GetFiles(_dir, "*mesura-tmp*"));

        Assert.Null(preferences.TryAgain());
        Assert.False(preferences.NotSaved);
        Assert.Equal("en", Open().Values.Language);
    }

    [Fact]
    public void A_file_damaged_while_Mesura_runs_is_left_for_the_user_to_repair()
    {
        Put(Mine);
        var preferences = Open();
        var before = Put("{ half");
        preferences.Values.Language = "en";

        Assert.NotNull(preferences.Save());

        Assert.Equal(PreferencesState.Damaged, preferences.State);
        Assert.Empty(preferences.Unknown); // read at start, so still known
        Assert.Equal(before, OnDisk);
    }

    [Fact]
    public void Preferences_whose_file_is_gone_come_back_from_the_copy()
    {
        Put(Mine);
        _ = Open();
        File.Delete(FilePath);

        var preferences = Open();
        Assert.Equal((PreferencesState.Loaded, true, "ru"), (preferences.State, preferences.FromCopy, preferences.Values.Language));

        preferences.Values.Outcome = "recommended-gaming";
        Assert.Null(preferences.Save());
        Assert.Equal((41, 2), (Saved.GetProperty("UpdateHighestSequencePreview").GetInt32(), Saved.GetProperty("ProfileGroupsOff").GetArrayLength()));
    }

    // ---- the copy itself can't be read (review of the fix, 2026-12-25) ---------------------------------------------------------

    private byte[] Copied()
    {
        Put(Mine);
        _ = Open();
        return File.ReadAllBytes(CopyPath);
    }

    /// <summary>The file is gone and another program holds the copy: that isn't a first start, and the defaults must not go over the only values the user has left.</summary>
    [Fact]
    public void A_missing_file_whose_copy_is_held_is_not_a_first_start()
    {
        var copy = Copied();
        File.Delete(FilePath);
        PreferencesFile preferences;
        using (new FileStream(CopyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            preferences = Open();
            Assert.Equal(PreferencesState.Held, preferences.State);
            Assert.NotEmpty(preferences.Unknown);
            preferences.Values.LastUpdateCheckUtc = "2026-12-25T09:00:00Z";
            Assert.NotNull(preferences.Save());
        }

        Assert.NotNull(preferences.Save());
        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.False(File.Exists(FilePath));
        Assert.Equal(copy, File.ReadAllBytes(CopyPath));
        Assert.Equal((PreferencesState.Loaded, "ru"), (Open().State, Open().Values.Language));
    }

    /// <summary>The file is damaged and the copy is held: a repair now would write the defaults over both, so it isn't offered until the copy was read.</summary>
    [Fact]
    public void A_damaged_file_whose_copy_is_held_waits_for_the_copy()
    {
        var copy = Copied();
        var damaged = Put("{ half");
        PreferencesFile preferences;
        using (new FileStream(CopyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            preferences = Open();
            Assert.Equal(PreferencesState.Held, preferences.State);
            Assert.NotNull(preferences.TryAgain());
            Assert.Equal(PreferencesState.Held, preferences.State);
        }

        Assert.NotNull(preferences.Repair(out _));
        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.Equal(damaged, OnDisk);
        Assert.Equal(copy, File.ReadAllBytes(CopyPath));

        var next = Open();
        Assert.Equal((PreferencesState.Damaged, "ru"), (next.State, next.Values.Language));
        Assert.Empty(next.Unknown);
    }

    [Fact]
    public void A_damaged_file_and_a_copy_with_one_bad_value_cost_only_that_value_and_a_repair_keeps_both()
    {
        _ = Copied();
        var copy = Encoding.UTF8.GetBytes(Mine.Replace("\"CheckForUpdates\": false", "\"CheckForUpdates\": \"maybe\"", StringComparison.Ordinal));
        File.WriteAllBytes(CopyPath, copy);
        var damaged = Put("{ half");

        var preferences = Open();

        Assert.Equal((PreferencesState.Damaged, "ru"), (preferences.State, preferences.Values.Language));
        Assert.Equal(["CheckForUpdates"], preferences.Unknown);
        Assert.Null(preferences.Repair(out _));
        var kept = Directory.GetFiles(_dir, "*.unreadable-*").Select(File.ReadAllBytes).ToList();
        Assert.Contains(damaged, kept);
        Assert.Contains(copy, kept);
        Assert.Equal("ru", Open().Values.Language);
    }

    /// <summary>Only a damaged copy is left: nothing is written over it without being asked, and the repair keeps it.</summary>
    [Fact]
    public void A_missing_file_with_a_damaged_copy_is_not_a_first_start_either()
    {
        _ = Copied();
        File.Delete(FilePath);
        var copy = "{ half"u8.ToArray();
        File.WriteAllBytes(CopyPath, copy);

        var preferences = Open();
        Assert.Equal(PreferencesState.Damaged, preferences.State);
        preferences.Values.Language = "ru";
        Assert.NotNull(preferences.Save());
        Assert.False(File.Exists(FilePath));
        Assert.Equal(copy, File.ReadAllBytes(CopyPath));

        Assert.Null(preferences.Repair(out var keptAs));
        Assert.Equal(copy, File.ReadAllBytes(keptAs!));
        Assert.Equal((PreferencesState.Loaded, "ru"), (Open().State, Open().Values.Language));
    }

    // ---- what can be read by the time of the repair (second review, 2026-12-25) ------------------------------------------------

    private static string MineWithOneBadValue => Mine.Replace("\"CheckForUpdates\": false", "\"CheckForUpdates\": \"maybe\"", StringComparison.Ordinal);

    /// <summary>The user puts back a file that is good but for one value while the window still works with the defaults: a repair would write those over everything the file holds.</summary>
    [Fact]
    public void A_repair_never_writes_defaults_over_what_the_file_holds_by_then()
    {
        Put("{ half");
        var preferences = Open();
        Assert.Equal(PreferencesState.Damaged, preferences.State);
        var mended = Put(MineWithOneBadValue);

        Assert.NotNull(preferences.Repair(out var keptAs));

        Assert.Equal((PreferencesState.Restart, null), (preferences.State, keptAs));
        Assert.Equal(mended, OnDisk);
        var next = Open();
        Assert.Equal(("ru", "preview", 41L), (next.Values.Language, next.Values.UpdateChannel, next.Values.UpdateHighestSequencePreview));
        Assert.Equal(["CheckForUpdates"], next.Unknown);
        Assert.Null(next.Repair(out _));
        Assert.Equal("ru", Saved.GetProperty("Language").GetString());
    }

    /// <summary>The same without anybody's hand: held at the start, and one bad value in it when it is free.</summary>
    [Fact]
    public void A_file_held_at_the_start_with_one_bad_value_is_for_a_new_start_not_for_a_repair()
    {
        var before = Put(MineWithOneBadValue);
        PreferencesFile preferences;
        using (Hold())
        {
            preferences = Open();
        }

        Assert.NotNull(preferences.TryAgain());

        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.NotNull(preferences.Repair(out _));
        Assert.Equal(before, OnDisk);
    }

    /// <summary>The copy gave the values, and the file put back meanwhile holds newer ones beside a bad one: those are the user's, not the copy's.</summary>
    [Fact]
    public void A_repair_never_writes_the_copys_older_values_over_the_files()
    {
        _ = Copied();
        Put("{ half");
        var preferences = Open();
        Assert.Equal((PreferencesState.Damaged, "ru"), (preferences.State, preferences.Values.Language));
        var newer = Put(MineWithOneBadValue.Replace("\"ru\"", "\"en\"", StringComparison.Ordinal));

        Assert.NotNull(preferences.Repair(out _));

        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.Equal(newer, OnDisk);
        Assert.Equal("en", Open().Values.Language);
    }

    /// <summary>Both were damaged, and by the time of the repair the copy is whole: it holds what isn't known here, and a repair would replace it.</summary>
    [Fact]
    public void A_repair_never_replaces_a_copy_that_can_be_read_by_then()
    {
        var copy = Copied();
        File.WriteAllText(CopyPath, "{ half");
        Put("{ half");
        var preferences = Open();
        Assert.Equal(PreferencesState.Damaged, preferences.State);
        File.WriteAllBytes(CopyPath, copy);

        Assert.NotNull(preferences.Repair(out _));

        Assert.Equal(PreferencesState.Restart, preferences.State);
        Assert.Equal(copy, File.ReadAllBytes(CopyPath));
        Assert.Equal("ru", Open().Values.Language);
    }

    /// <summary>A bad start-up choice doesn't make the file look like it holds something else (what follows from it is worked out, not saved).</summary>
    [Fact]
    public void A_bad_start_up_choice_in_a_saved_file_can_still_be_repaired()
    {
        _ = Copied();
        var preferences = Open();
        preferences.Values.Language = "en";
        Assert.Null(preferences.Save());
        Put(Encoding.UTF8.GetString(OnDisk).Replace("\"StartupMode\": \"normal\"", "\"StartupMode\": 5", StringComparison.Ordinal));

        var next = Open();

        Assert.Equal((PreferencesState.Damaged, "normal"), (next.State, next.Values.StartupMode));
        Assert.Null(next.Repair(out _));
        Assert.Equal("normal", Open().Values.StartupMode);
    }

    /// <summary>After a repair the next damage is a new story: nothing remembered from the start decides or words it.</summary>
    [Fact]
    public void Damage_after_a_repair_can_be_repaired_again()
    {
        _ = Copied();
        File.Delete(FilePath);
        File.WriteAllText(CopyPath, "{ half");
        var preferences = Open();
        Assert.Null(preferences.Repair(out _));
        Put("{ half again");
        preferences.Values.Language = "ru";
        Assert.NotNull(preferences.Save());
        Assert.NotNull(preferences.Save()); // whatever saves in the background

        Assert.Equal(PreferencesState.Damaged, preferences.State);
        Assert.Null(preferences.Repair(out _));
        Assert.Equal("ru", Open().Values.Language);
    }

    /// <summary>With a good file the state of the copy costs nothing: it is made anew.</summary>
    [Fact]
    public void A_good_file_mends_a_damaged_copy()
    {
        _ = Copied();
        File.WriteAllText(CopyPath, "{ half");
        Assert.Equal(PreferencesState.Loaded, Open().State);
        File.Delete(FilePath);
        Assert.Equal("ru", Open().Values.Language);
    }

    /// <summary>JSON lets a file spell half a character ("\ud83d"); reading such a value fails in another way than bad JSON does, and Mesura must still start.</summary>
    [Fact]
    public void A_value_with_half_a_character_costs_only_itself()
    {
        var before = Put(Mine.Replace("mine.json", "\\ud83d.json", StringComparison.Ordinal));

        var preferences = Open();

        Assert.Equal((PreferencesState.Damaged, "ru"), (preferences.State, preferences.Values.Language));
        Assert.Equal(["SavedConfiguration"], preferences.Unknown);
        Assert.Equal(before, OnDisk);
    }

    // ---- the window ------------------------------------------------------------------------------------------------------------

    /// <summary>Settings marks the choices in effect when it opens. In Candidate E that chose them, and saved.</summary>
    [Fact]
    public void Showing_a_choice_doesnt_make_it()
    {
        var made = new List<string>();
        var choice = new FilterChoice("stable", () => "Stable", made.Add);

        choice.Show();

        Assert.True(choice.IsSelected);
        Assert.Empty(made);
        choice.IsSelected = true;
        Assert.Equal(["stable"], made);
    }

    /// <summary>A setup saved while the preferences can't be read must not carry the default NVIDIA configuration as this PC's own; restored later it would replace the real one.</summary>
    [Fact]
    public void A_setup_saved_with_unread_preferences_carries_no_NVIDIA_configuration()
    {
        var hardware = new Mesura.Core.Hardware.HardwareProfile(null!, Mesura.Core.Hardware.DeviceForm.Desktop, null!, null, null,
            [new Mesura.Core.Hardware.GpuProfile("GeForce", Mesura.Core.Hardware.GpuMaker.Nvidia, 0x10DE, 1, "1.0", false)], [], []);
        Assert.NotNull(ProfilesViewModel.NvidiaToSave(Open(), hardware)); // nothing chosen: the default is what this PC uses

        Put("{ half");

        Assert.Null(ProfilesViewModel.NvidiaToSave(Open(), hardware));
    }

    /// <summary>A saved "start without administrator rights" that can't be read must not become the default, which asks for them.</summary>
    [Fact]
    public void A_start_up_choice_that_could_not_be_read_doesnt_ask_for_administrator_rights()
    {
        Put("{ half");
        Assert.Equal(Mesura.Core.Support.StartupAction.Continue, StartupChoice.Decide(Open(), alreadyElevated: false, relaunched: false, noElevateArgument: false, trayStart: false));
    }
}
