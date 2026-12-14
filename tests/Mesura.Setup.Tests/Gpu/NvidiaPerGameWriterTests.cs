using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F2 (F2-03, OD-2 = C), as narrowed by owner decision Q-1 (2026-12-05, with OD-6: per game is read only): reading the NVIDIA driver profile a game uses, and undoing per-game changes a 1.0 development build recorded, against the fake NVAPI with the real ABI (NVDRS_PROFILE_V1, NVDRS_APPLICATION_V4, the lookup functions' ids). The writer has no per-game write any more.
/// The profile the driver applies is found by the full path; a missing, ambiguous, unreadable or global answer writes nothing anywhere; the four states from before (02-C.2) in a game's profile
/// are undone exactly; no function that creates, deletes or resets a profile or an application is ever asked for, on any path. Model validation only (HW-N6 is the owner's).
/// </summary>
[Collection("fake-nvapi")]
public sealed class NvidiaPerGameWriterTests : IDisposable
{
    private const uint PowerId = 0x1057EB71;
    private const uint LatencyId = 0x007BA09E;
    private const uint ShaderId = 0x00AC8497;
    private const string GamePath = @"C:\Games\Example\example.exe";
    private const string GameProfile = "Example Game";

    private static readonly uint[] NeverAsked =
    [
        0xcc176068, 0x4347a9de, 0x17093206, 0xc5ea85a1,   // CreateProfile, CreateApplication, DeleteProfile, DeleteApplicationEx (OD-2)
        0xfa5f6134, 0x5927b094, 0x53f0381e,               // RestoreProfileDefault, RestoreAllDefaults, RestoreProfileDefaultSetting (OD-1)
        0x1c89c5df,                                       // SetCurrentGlobalProfile
    ];

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-nvidia-game-").FullName;
    private GpuRoleAssessment _roles = NvidiaDesktop();
    private long _tick;
    private nint _game;
    private nint _other;

    public NvidiaPerGameWriterTests()
    {
        FakeNvapi.Reset();
        FakeNvapi.BaseSettings[ShaderId] = new FakeNvSetting(0x4000);   // unrelated, never moves
        var game = new FakeNvProfile { Name = GameProfile, Predefined = true };
        game.Apps.Add(("example.exe", "Example", true));
        game.Apps.Add(("example_launcher.exe", "Example Launcher", true));
        game.Settings[ShaderId] = new FakeNvSetting(0x2000, Location: 0);   // the game profile's own unrelated value
        _game = FakeNvapi.AddProfile(game);
        var other = new FakeNvProfile { Name = "Another Game" };
        other.Apps.Add(("another.exe", null, true));
        other.Settings[PowerId] = new FakeNvSetting(4, Location: 0);
        _other = FakeNvapi.AddProfile(other);
    }

    public void Dispose()
    {
        FakeNvapi.Reset();
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private NvidiaDrsWriter Writer(bool driver = true) =>
        new(Store, driver ? static () => FakeNvapi.EntryPoints() : static () => null, () => _roles, () => new DateTimeOffset(2026, 12, 4, 3, 0, 0, TimeSpan.Zero).AddTicks(++_tick));

    private static GpuAdapterFact Gpu(string luid, string name, int vendor, bool integrated) => new(luid, name, vendor, 0x2206, 0xA1, integrated, true, "1.0", 0);

    private static GpuRoleAssessment NvidiaDesktop() => GpuRoles.Assess([Gpu("N", "NVIDIA GeForce RTX 3080", DrsSettings.NvidiaVendorId, integrated: false)], null, ["N"]);

    private static NvidiaChange PreferMax => new(DrsSettings.PowerMode, 1);

    private FakeNvProfile Game => FakeNvapi.Profiles[_game];

    private static void AssertNothingForbiddenAskedAndSessionsClosed()
    {
        Assert.All(NeverAsked, id => Assert.DoesNotContain(id, FakeNvapi.Requested));
        Assert.Equal(FakeNvapi.SessionsOpened, FakeNvapi.SessionsDestroyed);
        Assert.False(FakeNvapi.Initialised);
    }

    private void AssertBaseAndOtherProfilesUntouched()
    {
        Assert.Equal(new FakeNvSetting(0x4000), FakeNvapi.BaseSettings[ShaderId]);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(PowerId));
        Assert.Equal(new FakeNvSetting(4, Location: 0), FakeNvapi.Profiles[_other].Settings[PowerId]);
        Assert.Equal(new FakeNvSetting(0x2000, Location: 0), Game.Settings[ShaderId]);
    }

    // ---- finding the profile -----------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_profile_the_driver_applies_is_read_with_its_programs_and_nothing_is_written()
    {
        var reading = Writer().ReadGame(GamePath);

        var profile = Assert.IsType<NvidiaGameProfile>(reading.Profile);
        Assert.Equal(NvidiaGameProfileKind.Found, profile.Kind);
        Assert.Equal(GameProfile, profile.ProfileName);
        Assert.True(profile.Predefined);
        Assert.Equal(2, profile.ApplicationCount);
        Assert.Equal(["example.exe", "example_launcher.exe"], profile.Applications.Select(a => a.Name));
        Assert.Equal("Example Launcher", profile.Applications[1].FriendlyName);
        Assert.Null(profile.Unavailable);
        Assert.Equal(DrsSettings.PerGame, reading.Settings.Select(s => s.Setting));
        Assert.All(reading.Settings, s => Assert.Equal(DrsStateKind.Absent, s.State!.Kind));
        Assert.Empty(FakeNvapi.Writes);
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Theory]
    [InlineData(-166, NvidiaGameProfileKind.NoProfile)]       // EXECUTABLE_NOT_FOUND
    [InlineData(-182, NvidiaGameProfileKind.Ambiguous)]       // EXECUTABLE_PATH_IS_AMBIGUOUS
    [InlineData(-170, NvidiaGameProfileKind.Unreadable)]      // an unknown code (U-N3: APPLICATION_NOT_FOUND has no value in the header)
    [InlineData(-163, NvidiaGameProfileKind.Unreadable)]
    [InlineData(-1, NvidiaGameProfileKind.Unreadable)]
    public void Without_a_suitable_profile_per_game_is_unavailable_and_nothing_is_created_or_written_anywhere(int status, NvidiaGameProfileKind kind)
    {
        FakeNvapi.FindStatus = status;
        var store = Store;

        var reading = Writer().ReadGame(GamePath);

        Assert.Equal(kind, reading.Profile!.Kind);
        Assert.NotNull(reading.Profile.Unavailable);
        Assert.Empty(reading.Settings);
        Assert.Empty(store.ListNvidiaChanges());
        Assert.Empty(FakeNvapi.Writes);                     // nothing in the game, and never the Base Profile instead
        AssertBaseAndOtherProfilesUntouched();
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Fact]
    public void No_profile_and_an_unknown_answer_are_told_apart()
    {
        FakeNvapi.FindStatus = -166;
        var none = Writer().ReadGame(GamePath).Profile!;
        FakeNvapi.FindStatus = -170;
        var unknown = Writer().ReadGame(GamePath).Profile!;

        Assert.Contains("Mesura does not create driver profiles", none.Unavailable, StringComparison.Ordinal);
        Assert.Contains("not the same as having none", unknown.Unavailable, StringComparison.Ordinal);
    }

    [Fact]
    public void A_program_without_any_profile_reads_as_no_profile()
    {
        var reading = Writer().ReadGame(@"D:\Other\nothing.exe");

        Assert.Equal(NvidiaGameProfileKind.NoProfile, reading.Profile!.Kind);
        Assert.Empty(FakeNvapi.Writes);
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Theory]
    [InlineData(0x2000)]   // the Base Profile
    [InlineData(0x3000)]   // another current global profile
    public void An_answer_naming_the_global_settings_is_not_a_game_profile_and_nothing_falls_back_to_them(int handle)
    {
        FakeNvapi.GlobalIsBase = handle == 0x2000;
        FakeNvapi.FindAnswersHandle = handle;

        var reading = Writer().ReadGame(GamePath);

        Assert.False(reading.Profile!.Usable);
        Assert.Contains("global settings", reading.Profile.Unavailable, StringComparison.Ordinal);
        Assert.Empty(reading.Settings);
        Assert.Empty(FakeNvapi.Writes);
        AssertBaseAndOtherProfilesUntouched();
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Fact]
    public void A_profile_whose_details_can_not_be_read_is_unreadable()
    {
        FakeNvapi.ProfileInfoStatus = -1;

        Assert.Equal(NvidiaGameProfileKind.Unreadable, Writer().ReadGame(GamePath).Profile!.Kind);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Theory]
    [InlineData("example.exe")]
    [InlineData(@"Games\example.exe")]
    [InlineData(@"C:\Games\example.txt")]
    [InlineData(@"C:\Games\*.exe")]
    [InlineData("")]
    public void Only_a_full_exe_path_is_asked_about_and_nvapi_is_not_even_opened_otherwise(string path)
    {
        Assert.Null(Writer().ReadGame(path).Profile);
        Assert.Equal(0, FakeNvapi.SessionsOpened);
    }

    [Fact]
    public void Without_nvapi_nothing_is_read_or_written()
    {
        Assert.Null(Writer(driver: false).ReadGame(GamePath).Profile);
        Assert.Empty(Store.ListNvidiaChanges());
        Assert.Empty(FakeNvapi.Writes);
    }

    // ---- owner decision Q-1 (with OD-6): per game is read only ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_writer_has_no_per_game_write_left_and_reading_a_game_is_its_only_game_method()
    {
        // The per-game write of the 1.0 development builds (PreviewGame, ApplyGame) is withdrawn: no caller (the command line, the engine, a test) can ask this writer to write a game's profile.
        var gameMethods = typeof(NvidiaDrsWriter).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static)
            .Where(m => m.DeclaringType == typeof(NvidiaDrsWriter) && m.Name.Contains("Game", StringComparison.Ordinal)).Select(m => m.Name).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(["ReadGame"], gameMethods);
        Assert.DoesNotContain(typeof(NvidiaDrsWriter).GetMethods(), m => m.GetParameters().Any(p => p.ParameterType == typeof(NvidiaChange)) && m.GetParameters().Any(p => p.Name == "path"));
    }

    [Fact]
    public void Reading_a_game_with_values_in_its_profile_writes_creates_and_saves_nothing()
    {
        Game.Settings[PowerId] = new FakeNvSetting(0, Location: 0);
        Game.Settings[LatencyId] = new FakeNvSetting(1, Location: 0);

        var reading = Writer().ReadGame(GamePath);

        Assert.Equal([DrsStateKind.UserValue, DrsStateKind.UserValue], reading.Settings.Select(s => s.State!.Kind));
        Assert.Empty(FakeNvapi.Writes);                                       // no SetSetting, no DeleteProfileSetting, no SaveSettings
        Assert.Empty(Store.ListNvidiaChanges());
        Assert.Equal(new FakeNvSetting(0, Location: 0), Game.Settings[PowerId]);
        AssertBaseAndOtherProfilesUntouched();
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    // ---- per-game changes recorded by a 1.0 development build: they still undo exactly -------------------------------------------------------------------------

    private long _recorded;

    /// <summary>
    /// A per-game change as a 1.0 development build kept it (F2-03, before Q-1 withdrew the write): the state from before, read as that build read it, on disk; the value in the game's profile as
    /// its write left it; the record settled as <paramref name="status"/>. Built here because no code in this version can write it.
    /// </summary>
    private NvidiaChangeRecord Recorded(NvidiaChange change, GpuChangeStatus status = GpuChangeStatus.Applied)
    {
        var before = Writer().ReadGame(GamePath).Settings.Single(s => s.Setting == change.Setting).State!;
        Game.Settings[change.Setting.Id] = new FakeNvSetting(change.Value, Location: 0);
        var after = Writer().ReadGame(GamePath).Settings.Single(s => s.Setting == change.Setting).State!;
        // Kept a day before the writer's own clock (a development build recorded it earlier), so an id the writer makes now never meets it.
        var record = new NvidiaChangeRecord($"20261203T03000000000{++_recorded:00}Z-gpu-nvidia", new DateTimeOffset(2026, 12, 3, 3, 0, 0, TimeSpan.Zero), change.Setting.Key, change.Setting.Id,
            GameProfile, "NVIDIA GeForce RTX 3080", change.Value, before, status, "Recorded before the write, in an existing game profile.", status == GpuChangeStatus.Applied ? after : null, null, GamePath);
        Store.WriteNvidiaChange(record.Id, record.ToJson());
        FakeNvapi.Writes.Clear();
        return record;
    }

    public static TheoryData<string> States => ["absent", "user", "predefined", "inherited"];

    [Theory]
    [MemberData(nameof(States))]
    public void Each_state_from_before_a_recorded_per_game_change_is_put_back_exactly_in_the_game_profile_only(string state)
    {
        DrsStateKind expected;
        switch (state)
        {
            case "user":
                Game.Settings[PowerId] = new FakeNvSetting(0, Location: 0);   // set by the user in NVIDIA Control Panel for this game
                expected = DrsStateKind.UserValue;
                break;
            case "predefined":
                Game.PredefinedValues[PowerId] = 5;
                expected = DrsStateKind.PredefinedHere;
                break;
            case "inherited":
                FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(2);          // the Base Profile's value shows through
                expected = DrsStateKind.Inherited;
                break;
            default:
                expected = DrsStateKind.Absent;
                break;
        }

        var baseBefore = new Dictionary<uint, FakeNvSetting>(FakeNvapi.BaseSettings);
        var record = Recorded(PreferMax);
        Assert.Equal(expected, record.Before.Kind);
        Assert.True(record.IsGame);
        Assert.True(DrsRules.IsTrustworthy(record, out _, out _));

        var undo = Writer().Revert(record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.Equal(state == "user" ? [$"set 0x{PowerId:X8}=0 @{GameProfile}", "save"] : [$"delete 0x{PowerId:X8} @{GameProfile}", "save"], FakeNvapi.Writes);
        var after = Writer().ReadGame(GamePath).Settings.Single(s => s.Setting == DrsSettings.PowerMode).State!;
        Assert.Equal(expected, after.Kind);
        Assert.Equal(record.Before.Value, after.Value);
        Assert.Equal(baseBefore, FakeNvapi.BaseSettings);                                  // the Base Profile is untouched
        Assert.Equal(new FakeNvSetting(0x2000, Location: 0), Game.Settings[ShaderId]);     // the profile's unrelated value
        Assert.Equal(new FakeNvSetting(4, Location: 0), FakeNvapi.Profiles[_other].Settings[PowerId]);
        Assert.Equal(GpuChangeStatus.Reverted, Writer().Revert(record.Id, apply: true).Status); // a second undo changes nothing
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Fact]
    public void An_inherited_value_that_changed_in_the_base_profile_since_is_still_restored_by_removing_mesuras_value()
    {
        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(2);
        var record = Recorded(PreferMax);
        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(3);   // the user changed the global setting meanwhile

        var undo = Writer().Revert(record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.False(Game.Settings.ContainsKey(PowerId));
        Assert.Equal(new FakeNvSetting(3), FakeNvapi.BaseSettings[PowerId]);      // the global choice is left as it is
    }

    [Fact]
    public void A_value_changed_since_in_the_game_profile_is_left_alone_by_undo()
    {
        var record = Recorded(PreferMax);
        Game.Settings[PowerId] = new FakeNvSetting(3, Location: 0);   // NVIDIA Control Panel, later

        var undo = Writer().Revert(record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.NotWritten, undo.Status);
        Assert.Contains("changed after Mesura wrote it", undo.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Equal(new FakeNvSetting(3, Location: 0), Game.Settings[PowerId]);
    }

    [Fact]
    public void A_profile_that_is_gone_at_undo_is_never_made_again()
    {
        var record = Recorded(PreferMax);
        FakeNvapi.Profiles.Remove(_game);

        var undo = Writer().Revert(record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Failed, undo.Status);
        Assert.Contains("does not create profiles", undo.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Fact]
    public void A_run_that_died_before_the_write_is_settled_by_undo_and_settling_again_changes_nothing()
    {
        // The record was kept (journal-first) and the process died before SetSetting: the driver shows the state from before.
        var record = new NvidiaChangeRecord("20261204T0300000000001Z-gpu-nvidia", DateTimeOffset.UtcNow, "power-mode", PowerId, GameProfile, "NVIDIA GeForce RTX 3080", 1, DrsSettingState.Absent,
            GpuChangeStatus.Written, "Recorded before the write, in an existing game profile.", null, null, GamePath);
        Store.WriteNvidiaChange(record.Id, record.ToJson());

        var first = Writer().Revert(record.Id, apply: true);
        var second = Writer().Revert(record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.NotWritten, first.Status);
        Assert.Equal(GpuChangeStatus.NotWritten, second.Status);
        Assert.Contains("Nothing to undo", second.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Fact]
    public void A_run_that_died_after_the_save_is_undone_from_its_record()
    {
        var record = Recorded(PreferMax, GpuChangeStatus.Written);   // the process died before settling its record; the value is in place

        Assert.Equal(GpuChangeStatus.Reverted, Writer().Revert(record.Id, apply: true).Status);
        Assert.False(Game.Settings.ContainsKey(PowerId));
    }

    [Fact]
    public void A_recorded_low_latency_per_game_change_is_undone_like_power_mode()
    {
        var record = Recorded(new NvidiaChange(DrsSettings.LowLatency, 1));

        Assert.Equal(GpuChangeStatus.Reverted, Writer().Revert(record.Id, apply: true).Status);
        Assert.False(Game.Settings.ContainsKey(LatencyId));
        AssertBaseAndOtherProfilesUntouched();
    }

    // ---- F2-01 on the command line: the OD-1 sentence only for a value set outside Mesura (the Base Profile writer, unchanged by Q-1) ---------------------------

    [Fact]
    public void The_base_profile_preview_discloses_a_replaced_outside_value_but_not_mesuras_own_or_an_absent_one()
    {
        static bool Od1(NvidiaChangeOutcome o) => o.Notes.Any(n => n.Contains("replaces", StringComparison.OrdinalIgnoreCase) && n.Contains("Undo", StringComparison.Ordinal));

        Assert.False(Od1(Writer().Preview(new NvidiaChange(DrsSettings.LowLatency, 1))));       // absent: nothing set outside Mesura

        FakeNvapi.BaseSettings[LatencyId] = new FakeNvSetting(3);                               // a .nip import
        Assert.True(Od1(Writer().Preview(new NvidiaChange(DrsSettings.LowLatency, 1))));

        FakeNvapi.BaseSettings.Remove(LatencyId);
        FakeNvapi.Predefined[LatencyId] = 2;                                                    // NVIDIA's predefined value
        Assert.Contains(Writer().Preview(new NvidiaChange(DrsSettings.LowLatency, 1)).Notes, n => n.Contains("NVIDIA's predefined value", StringComparison.Ordinal));

        FakeNvapi.Predefined.Clear();
        Assert.Equal(GpuChangeStatus.Applied, Writer().Apply(new NvidiaChange(DrsSettings.LowLatency, 3)).Status);   // Mesura's own 3
        Assert.False(Od1(Writer().Preview(new NvidiaChange(DrsSettings.LowLatency, 1))));
    }

    // ---- the trust rule for per-game records ----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("frame-limit", 0x10835002u, GameProfile, GamePath)]           // not a per-game setting
    [InlineData("power-mode", PowerId, GameProfile, null)]                    // a game profile without the program
    [InlineData("power-mode", PowerId, GameProfile, "example.exe")]           // not a full path
    [InlineData("power-mode", PowerId, NvidiaChangeRecord.BaseProfile, GamePath)] // the Base Profile with a program
    [InlineData("power-mode", PowerId, "", GamePath)]
    public void Per_game_records_mesura_could_not_have_made_are_refused_before_nvapi_is_opened(string key, uint id, string profile, string? application)
    {
        const string recordId = "20261204T0300000000009Z-gpu-nvidia";
        var record = new NvidiaChangeRecord(recordId, DateTimeOffset.UtcNow, key, id, profile, null, 1, DrsSettingState.Absent, GpuChangeStatus.Applied, "crafted", null, null, application);
        Store.WriteNvidiaChange(recordId, record.ToJson());

        var undo = Writer().Revert(recordId, apply: true);

        Assert.Equal(GpuChangeStatus.Failed, undo.Status);
        Assert.Equal(0, FakeNvapi.SessionsOpened);
        Assert.False(DrsRules.IsTrustworthy(record, out _, out _));
    }

    [Fact]
    public void A_per_game_record_round_trips_and_a_base_record_keeps_its_old_shape()
    {
        var game = Recorded(PreferMax);
        var json = Store.ReadNvidiaChange(game.Id)!;
        Assert.Equal(game, NvidiaChangeRecord.FromJson(json));
        Assert.True(DrsRules.IsTrustworthy(NvidiaChangeRecord.FromJson(json), out _, out _));

        var applied = Writer().Apply(new NvidiaChange(DrsSettings.LowLatency, 1));
        Assert.True(applied.Record is not null, applied.Message);
        var baseRecord = applied.Record!;
        Assert.DoesNotContain("\"Application\"", Store.ReadNvidiaChange(baseRecord.Id)!, StringComparison.Ordinal);
        Assert.False(baseRecord.IsGame);
    }
}
