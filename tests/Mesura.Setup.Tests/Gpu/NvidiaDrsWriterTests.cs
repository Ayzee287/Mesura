using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// The NVIDIA driver-settings writer (1.0 P3) against the fake NVAPI with the real ABI (function ids, structure version and offsets; a DRS session that stages changes until SaveSettings): the four states
/// from before (02-C.2) and their exact undo, record first, an independent read-back, every failure the brief lists, and that no profile, application or reset function is ever asked for (OD-1, OD-2).
/// Model validation only: nothing here touches a real NVIDIA driver (HW-N1, HW-N2, HW-N3, HW-N5 are the owner's).
/// </summary>
[Collection("fake-nvapi")]
public sealed class NvidiaDrsWriterTests : IDisposable
{
    private const uint PowerId = 0x1057EB71;
    private const uint LatencyId = 0x007BA09E;
    private const uint VsyncId = 0x00A879CF;
    private const uint ShaderId = 0x00AC8497;
    private const uint FrameId = 0x10835002;

    private static readonly uint[] NeverAsked =
    [
        0xcc176068, 0x4347a9de, 0x17093206, 0xc5ea85a1,   // CreateProfile, CreateApplication, DeleteProfile, DeleteApplicationEx (OD-2)
        0xfa5f6134, 0x5927b094, 0x53f0381e,               // RestoreProfileDefault, RestoreAllDefaults, RestoreProfileDefaultSetting (OD-1: an undo never resets)
        0x1c89c5df,                                       // SetCurrentGlobalProfile
    ];

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-nvidia-").FullName;
    private GpuRoleAssessment _roles = NvidiaDesktop();

    public NvidiaDrsWriterTests()
    {
        FakeNvapi.Reset();
        FakeNvapi.BaseSettings[ShaderId] = new FakeNvSetting(0x4000);   // an unrelated value that must never move
        FakeNvapi.BaseSettings[0x00A879CF] = new FakeNvSetting(0x08416747); // V-Sync force off from a .nip: never touched by P3
    }

    public void Dispose()
    {
        FakeNvapi.Reset();
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private long _tick;

    private NvidiaDrsWriter Writer(bool driver = true) =>
        new(Store, driver ? static () => FakeNvapi.EntryPoints() : static () => null, () => _roles, () => new DateTimeOffset(2026, 11, 27, 3, 0, 0, TimeSpan.Zero).AddTicks(++_tick));

    private static GpuAdapterFact Gpu(string luid, string name, int vendor, bool integrated) => new(luid, name, vendor, 0x2206, 0xA1, integrated, true, "1.0", 0);

    private static GpuRoleAssessment NvidiaDesktop() => GpuRoles.Assess([Gpu("N", "NVIDIA GeForce RTX 3080", DrsSettings.NvidiaVendorId, integrated: false)], null, ["N"]);

    private static NvidiaChange PreferMax => new(DrsSettings.PowerMode, 1);

    private static Dictionary<uint, FakeNvSetting> Snapshot() => new(FakeNvapi.BaseSettings);

    private static void AssertUnrelatedUntouched(Dictionary<uint, FakeNvSetting> before, uint changed)
    {
        foreach (var (id, setting) in before.Where(p => p.Key != changed))
        {
            Assert.Equal(setting, FakeNvapi.BaseSettings[id]);
        }

        Assert.Equal(before.Keys.Where(k => k != changed).Order(), FakeNvapi.BaseSettings.Keys.Where(k => k != changed).Order());
    }

    private static void AssertNothingForbiddenAskedAndSessionsClosed()
    {
        Assert.All(NeverAsked, id => Assert.DoesNotContain(id, FakeNvapi.Requested));
        Assert.Equal(FakeNvapi.SessionsOpened, FakeNvapi.SessionsDestroyed);
        Assert.False(FakeNvapi.Initialised);
    }

    // ---- the four states from before and their exact undo ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Absent_before_the_write_is_absent_again_after_the_undo_not_an_explicit_default()
    {
        var before = Snapshot();

        var applied = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(new FakeNvSetting(1), FakeNvapi.BaseSettings[PowerId]);
        Assert.Equal(DrsSettingState.Absent, applied.Record!.Before);
        Assert.Equal(["set 0x1057EB71=1", "save"], FakeNvapi.Writes);

        var undo = Writer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(PowerId));   // DeleteProfileSetting, not "set back to 5"
        Assert.Equal(["set 0x1057EB71=1", "save", "delete 0x1057EB71", "save"], FakeNvapi.Writes);
        AssertUnrelatedUntouched(before, PowerId);
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Fact]
    public void A_user_value_from_a_nip_import_is_replaced_said_so_and_put_back_exactly()
    {
        FakeNvapi.BaseSettings[LatencyId] = new FakeNvSetting(3);   // set outside Mesura (OD-1)
        var before = Snapshot();

        var preview = Writer().Preview(new NvidiaChange(DrsSettings.LowLatency, 1));
        Assert.Contains(preview.Notes, n => n.Contains("replaces a value set outside Mesura", StringComparison.Ordinal));
        Assert.Contains(preview.Notes, n => n.Contains("Low Latency On", StringComparison.Ordinal));
        Assert.Empty(FakeNvapi.Writes);

        var applied = Writer().Apply(new NvidiaChange(DrsSettings.LowLatency, 1));
        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(DrsSettingState.User(3) with { Location = 2 }, applied.Record!.Before);

        Writer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(new FakeNvSetting(3), FakeNvapi.BaseSettings[LatencyId]);   // SetSetting(3): the exact value, as a user value
        Assert.Contains("set 0x007BA09E=3", FakeNvapi.Writes);
        AssertUnrelatedUntouched(before, LatencyId);
        AssertNothingForbiddenAskedAndSessionsClosed();
    }

    [Fact]
    public void Nvidias_predefined_value_comes_back_by_removing_mesuras_value()
    {
        FakeNvapi.Predefined[PowerId] = 5;

        var applied = Writer().Apply(PreferMax);
        Assert.Equal(DrsStateKind.PredefinedHere, applied.Record!.Before.Kind);

        var undo = Writer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.Equal(DrsStateKind.PredefinedHere, undo.Current!.Kind);
        Assert.Equal(5u, undo.Current.Value);
        Assert.Contains("delete 0x1057EB71", FakeNvapi.Writes);
    }

    [Fact]
    public void An_inherited_value_is_classified_and_undone_by_removing_mesuras_value()
    {
        FakeNvapi.Inherited[FrameId] = 60;   // seen from the global profile

        var applied = Writer().Apply(new NvidiaChange(DrsSettings.FrameRateLimit, 141));
        Assert.Equal(DrsStateKind.Inherited, applied.Record!.Before.Kind);

        var undo = Writer().Revert(applied.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.Equal(new DrsSettingState(DrsStateKind.Inherited, 60, 1), undo.Current);
        Assert.Contains("delete 0x10835002", FakeNvapi.Writes);
    }

    // ---- record first, read-back, OD-6 -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_record_with_the_state_from_before_is_on_disk_before_the_driver_is_touched()
    {
        NvidiaChangeRecord? atWrite = null;
        FakeNvapi.OnSet = () => atWrite = Store.ListNvidiaChanges().Select(id => NvidiaChangeRecord.FromJson(Store.ReadNvidiaChange(id)!)).SingleOrDefault();

        var applied = Writer().Apply(PreferMax, "20261127T0300000000001Z-gpu-nvidia");

        Assert.NotNull(atWrite);
        Assert.Equal(GpuChangeStatus.Written, atWrite!.Status);
        Assert.Equal("20261127T0300000000001Z-gpu-nvidia", atWrite.Id);
        Assert.Equal(DrsSettingState.Absent, atWrite.Before);
        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(NvidiaChangeRecord.BaseProfile, applied.Record!.Profile);
    }

    [Fact]
    public void Od6_power_and_low_latency_are_written_as_the_header_names_them_with_their_warnings_and_no_ultra()
    {
        Assert.Equal([(DrsSettings.PowerMode, 1u), (DrsSettings.LowLatency, 1u)], DrsSettings.MaximumOd6);

        var power = Writer().Preview(PreferMax);
        Assert.Contains(power.Notes, n => n.Contains("battery drains faster", StringComparison.Ordinal) && n.Contains("no frame-rate or latency gain is promised", StringComparison.Ordinal));

        Assert.Equal(GpuChangeStatus.Applied, Writer().Apply(PreferMax).Status);
        Assert.Equal(GpuChangeStatus.Applied, Writer().Apply(new NvidiaChange(DrsSettings.LowLatency, 1)).Status);
        Assert.Equal(1u, FakeNvapi.BaseSettings[PowerId].Value);
        Assert.Equal(1u, FakeNvapi.BaseSettings[LatencyId].Value);
        Assert.Null(DrsSettings.ByKey("ultra"));
        Assert.Null(DrsSettings.LowLatency.Parse("ULTRA"));
    }

    // ---- refusals before anything --------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_already_set_value_writes_nothing()
    {
        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(1);

        var outcome = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Contains("already", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Empty(Store.ListNvidiaChanges());
    }

    [Fact]
    public void V_sync_is_read_only_and_a_value_the_header_does_not_allow_is_refused_before_the_driver_is_opened()
    {
        var vsync = Writer().Apply(new NvidiaChange(DrsSettings.VerticalSync, 0x47814940));
        Assert.Equal(GpuChangeStatus.NotWritten, vsync.Status);
        Assert.Contains("read only", vsync.Message, StringComparison.Ordinal);

        var tooHigh = Writer().Apply(new NvidiaChange(DrsSettings.PowerMode, 6));
        Assert.Equal(GpuChangeStatus.NotWritten, tooHigh.Status);

        Assert.Equal(0, FakeNvapi.SessionsOpened);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Equal(new FakeNvSetting(0x08416747), FakeNvapi.BaseSettings[VsyncId]);   // the .nip's V-Sync is left as it is
    }

    [Fact]
    public void Games_on_another_maker_or_an_unknown_gaming_gpu_change_nothing_and_a_hybrid_with_nvidia_gaming_is_allowed()
    {
        var intel = Gpu("I", "Intel(R) UHD Graphics", 0x8086, integrated: true);
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 4060 Laptop GPU", DrsSettings.NvidiaVendorId, integrated: false);
        var radeon = Gpu("R", "AMD Radeon RX 7900 XTX", 0x1002, integrated: false);

        _roles = GpuRoles.Assess([radeon, nvidia], ["R", "N"], ["R"]);   // games on the Radeon, a second NVIDIA card
        var other = Writer().Apply(PreferMax);
        Assert.Equal(GpuChangeStatus.NotWritten, other.Status);
        Assert.Contains("not on an NVIDIA GPU", other.Message, StringComparison.Ordinal);

        _roles = GpuRoles.Assess([intel, nvidia], null, ["I"]);          // hybrid without Windows' order: unknown
        Assert.Contains("couldn't establish", Writer().Apply(PreferMax).Message, StringComparison.Ordinal);
        Assert.Equal(0, FakeNvapi.SessionsOpened);

        _roles = GpuRoles.Assess([intel, nvidia], ["N", "I"], ["I"]);    // Optimus laptop: games on the NVIDIA GPU
        Assert.Equal(GpuChangeStatus.Applied, Writer().Apply(PreferMax).Status);
    }

    [Fact]
    public void No_driver_or_a_driver_without_the_drs_functions_is_a_failure_with_nothing_written()
    {
        Assert.Equal(GpuChangeStatus.Failed, Writer(driver: false).Apply(PreferMax).Status);

        FakeNvapi.Missing.Add(0x73bf8338);   // GetSetting
        var missing = Writer().Apply(PreferMax);
        Assert.Equal(GpuChangeStatus.Failed, missing.Status);
        Assert.Contains("lacks", missing.Message, StringComparison.Ordinal);

        FakeNvapi.Missing.Clear();
        FakeNvapi.InitializeStatus = -6;
        Assert.Equal(GpuChangeStatus.Failed, Writer().Apply(PreferMax).Status);

        Assert.Empty(FakeNvapi.Writes);
        Assert.Empty(Store.ListNvidiaChanges());
    }

    [Fact]
    public void Another_current_global_profile_than_the_base_profile_is_refused()
    {
        FakeNvapi.GlobalIsBase = false;

        var outcome = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Contains("current global profile is not the Base Profile", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Theory]
    [InlineData(-1, 0)]   // the read failed
    [InlineData(0, 1)]    // the setting is not a DWORD
    public void A_setting_that_does_not_read_cleanly_is_never_written_on_a_guess(int status, int type)
    {
        if (status != 0)
        {
            FakeNvapi.ReadStatus[PowerId] = status;
        }
        else
        {
            FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(3, Type: type);
        }

        var outcome = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Contains("could not be read cleanly", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Fact]
    public void A_duplicate_or_malformed_change_id_is_refused_and_a_record_is_never_overwritten()
    {
        const string id = "20261127T0300000000001Z-gpu-nvidia";
        Writer().Apply(PreferMax, id);
        var kept = Store.ReadNvidiaChange(id);
        FakeNvapi.Writes.Clear();

        Assert.Equal(GpuChangeStatus.Failed, Writer().Apply(new NvidiaChange(DrsSettings.LowLatency, 1), id).Status);
        Assert.Equal(GpuChangeStatus.Failed, Writer().Apply(PreferMax, "20261127T030000Z-gpu-antilag").Status);
        Assert.Equal(GpuChangeStatus.Failed, Writer().Apply(PreferMax, "../x").Status);

        Assert.Equal(kept, Store.ReadNvidiaChange(id));
        Assert.Empty(FakeNvapi.Writes);
    }

    // ---- write failures ------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_refused_set_leaves_the_state_from_before_and_a_failed_record()
    {
        FakeNvapi.SetStatus = -137;   // INVALID_USER_PRIVILEGE
        var before = Snapshot();

        var outcome = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.Failed, outcome.Status);
        Assert.Contains("administrator", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot());
        Assert.Equal(GpuChangeStatus.Failed, outcome.Record!.Status);
        Assert.DoesNotContain("save", FakeNvapi.Writes);
    }

    [Fact]
    public void A_save_that_fails_and_keeps_nothing_leaves_the_state_from_before()
    {
        FakeNvapi.SaveStatus = -1;
        var before = Snapshot();

        var outcome = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.Failed, outcome.Status);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void A_save_that_fails_but_keeps_the_value_after_all_is_never_called_applied_and_is_put_back()
    {
        // A4: the documentation does not say SaveSettings is atomic. A failure that kept the value anyway is put back from the record.
        FakeNvapi.SaveStatus = -1;
        FakeNvapi.SaveKeepsAnyway = true;
        var before = Snapshot();

        var outcome = Writer().Apply(PreferMax);

        Assert.NotEqual(GpuChangeStatus.Applied, outcome.Status);
        Assert.Equal(before, Snapshot());
        Assert.Contains("delete 0x1057EB71", FakeNvapi.Writes);
    }

    [Fact]
    public void A_driver_that_answers_success_and_keeps_the_old_value_is_not_confirmed_and_nothing_is_left()
    {
        FakeNvapi.IgnoresWrites = true;
        var before = Snapshot();

        var outcome = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.NotConfirmed, outcome.Status);
        Assert.Equal(before, Snapshot());
        Assert.Contains("nothing is left changed", outcome.Message, StringComparison.Ordinal);
    }

    // ---- undo ------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_value_changed_after_mesura_wrote_it_is_left_alone_by_the_undo()
    {
        var applied = Writer().Apply(PreferMax);
        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(2);   // the user re-imported a .nip afterwards
        FakeNvapi.Writes.Clear();

        var undo = Writer().Revert(applied.Record!.Id, apply: true);

        Assert.Equal(GpuChangeStatus.NotWritten, undo.Status);
        Assert.Contains("changed after Mesura wrote it", undo.Message, StringComparison.Ordinal);
        Assert.Equal(2u, FakeNvapi.BaseSettings[PowerId].Value);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Fact]
    public void A_failed_undo_keeps_the_change_recorded_and_can_be_run_again()
    {
        var applied = Writer().Apply(PreferMax);
        FakeNvapi.DeleteStatus = -1;

        var failed = Writer().Revert(applied.Record!.Id, apply: true);
        Assert.Equal(GpuChangeStatus.Failed, failed.Status);
        Assert.Equal(GpuChangeStatus.Applied, NvidiaChangeRecord.FromJson(Store.ReadNvidiaChange(applied.Record.Id)!)!.Status);
        Assert.Equal(1u, FakeNvapi.BaseSettings[PowerId].Value);

        FakeNvapi.DeleteStatus = 0;
        Assert.Equal(GpuChangeStatus.Reverted, Writer().Revert(applied.Record.Id, apply: true).Status);
        Assert.Equal(GpuChangeStatus.Reverted, Writer().Revert(applied.Record.Id, apply: true).Status);   // the second time: nothing to undo
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(PowerId));
    }

    [Fact]
    public void An_undo_preview_says_what_it_would_do_and_writes_nothing()
    {
        var applied = Writer().Apply(PreferMax);
        FakeNvapi.Writes.Clear();

        var preview = Writer().Revert(applied.Record!.Id, apply: false);

        Assert.StartsWith("Would remove Mesura's value", preview.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_interrupted_change_is_recovered_from_its_record_whether_or_not_the_driver_took_it(bool driverTookIt)
    {
        // The process died after the record and (maybe) after the save: the record still says Written.
        const string id = "20261127T0300000000009Z-gpu-nvidia";
        var record = new NvidiaChangeRecord(id, DateTimeOffset.UtcNow, "power-mode", PowerId, NvidiaChangeRecord.BaseProfile, "NVIDIA GeForce RTX 3080", 1, DrsSettingState.Absent,
            GpuChangeStatus.Written, "Recorded before the write.", null);
        Store.WriteNvidiaChange(id, record.ToJson());
        if (driverTookIt)
        {
            FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(1);
        }

        var undo = Writer().Revert(id, apply: true);

        Assert.Equal(driverTookIt ? GpuChangeStatus.Reverted : GpuChangeStatus.NotWritten, undo.Status);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(PowerId));
        Assert.Equal(driverTookIt ? new[] { "delete 0x1057EB71", "save" } : Array.Empty<string>(), FakeNvapi.Writes);
    }

    // ---- P3 audit V-1: crafted records never drive the driver ------------------------------------------------------------------------------------------------

    private const string CraftedId = "20261127T0400000000001Z-gpu-nvidia";

    private static string Crafted(string setting, uint settingId, uint requested, DrsSettingState before, string profile = NvidiaChangeRecord.BaseProfile) =>
        new NvidiaChangeRecord(CraftedId, DateTimeOffset.UtcNow, setting, settingId, profile, "NVIDIA GeForce RTX 3080", requested, before, GpuChangeStatus.Applied, "crafted", null).ToJson();

    /// <summary>Plants a record, makes the driver show what the record says Mesura wrote (so the "changed since" rule can't stop it), runs the undo and proves nothing reached NVAPI.</summary>
    private void AssertRefusedWithoutTouchingTheDriver(string json, uint shownId, uint shownValue, string because)
    {
        Store.WriteNvidiaChange(CraftedId, json);
        FakeNvapi.BaseSettings[shownId] = new FakeNvSetting(shownValue);
        var before = Snapshot();
        var file = Store.ReadNvidiaChange(CraftedId);

        var undo = Writer().Revert(CraftedId, apply: true);

        Assert.Equal(GpuChangeStatus.Failed, undo.Status);
        Assert.Contains(because, undo.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);                              // no SetSetting, DeleteProfileSetting or SaveSettings
        Assert.Equal(0, FakeNvapi.SessionsOpened);                   // NVAPI was not even opened
        Assert.DoesNotContain(0x577dd202u, FakeNvapi.Requested);
        Assert.DoesNotContain(0xe4a26362u, FakeNvapi.Requested);
        Assert.DoesNotContain(0xfcbc7e14u, FakeNvapi.Requested);
        Assert.Equal(before, Snapshot());
        Assert.Equal(file, Store.ReadNvidiaChange(CraftedId));       // the record is left as evidence, not consumed
    }

    [Fact]
    public void V1_a_crafted_vsync_record_is_refused_and_vsync_is_not_touched()
    {
        // Says Mesura forced V-Sync on over a user's force-off: an undo would force it off globally. V-Sync is read only, so no record of Mesura's can name it.
        AssertRefusedWithoutTouchingTheDriver(Crafted("vsync", VsyncId, 0x47814940, DrsSettingState.User(0x08416747)), VsyncId, 0x47814940, "read only");
    }

    [Fact]
    public void V1_a_record_for_a_setting_outside_the_catalog_is_refused()
    {
        AssertRefusedWithoutTouchingTheDriver(Crafted("power-mode", 0x12345678, 1, DrsSettingState.Absent), 0x12345678, 1, "not one of Mesura's NVIDIA settings");
    }

    [Fact]
    public void V1_a_record_whose_name_disagrees_with_its_id_is_refused()
    {
        AssertRefusedWithoutTouchingTheDriver(Crafted("low-latency", PowerId, 1, DrsSettingState.Absent), PowerId, 1, "carries the id of power-mode");
    }

    [Fact]
    public void V1_a_record_with_a_state_kind_that_does_not_exist_is_refused()
    {
        var json = Crafted("power-mode", PowerId, 1, DrsSettingState.User(5)).Replace("\"Kind\": \"UserValue\"", "\"Kind\": 7", StringComparison.Ordinal);
        Assert.Contains("\"Kind\": 7", json, StringComparison.Ordinal);
        AssertRefusedWithoutTouchingTheDriver(json, PowerId, 1, "state or status that doesn't exist");
    }

    [Fact]
    public void V1_a_record_whose_value_from_before_the_header_does_not_allow_is_refused()
    {
        AssertRefusedWithoutTouchingTheDriver(Crafted("power-mode", PowerId, 1, DrsSettingState.User(99)), PowerId, 1, "value NVIDIA's header doesn't allow");
    }

    [Fact]
    public void V1_a_record_with_a_valid_setting_but_a_requested_value_the_header_does_not_allow_is_refused()
    {
        AssertRefusedWithoutTouchingTheDriver(Crafted("power-mode", PowerId, 9, DrsSettingState.Absent), PowerId, 9, "is not one NVIDIA's header allows");
    }

    [Fact]
    public void V1_a_record_carrying_a_forged_writable_definition_or_another_profile_is_refused()
    {
        // The record has no definition of its own; extra properties claiming V-Sync is writable are ignored and the catalog decides.
        var forged = Crafted("vsync", VsyncId, 0x47814940, DrsSettingState.User(0x08416747))
            .Replace("\"Setting\": \"vsync\",", "\"Setting\": \"vsync\", \"Writable\": true, \"Definition\": { \"Key\": \"vsync\", \"Writable\": true, \"Min\": 0, \"Max\": 4294967295 },", StringComparison.Ordinal);
        Assert.Contains("\"Writable\": true", forged, StringComparison.Ordinal);
        AssertRefusedWithoutTouchingTheDriver(forged, VsyncId, 0x47814940, "read only");

        FakeNvapi.Reset();
        AssertRefusedWithoutTouchingTheDriver(Crafted("power-mode", PowerId, 1, DrsSettingState.Absent, profile: "Counter-Strike 2"), PowerId, 1, "Base Profile");
    }

    [Fact]
    public void V1_a_record_whose_id_differs_from_its_file_is_refused()
    {
        Store.WriteNvidiaChange("20261127T0400000000002Z-gpu-nvidia", Crafted("power-mode", PowerId, 1, DrsSettingState.Absent));
        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(1);

        var undo = Writer().Revert("20261127T0400000000002Z-gpu-nvidia", apply: true);

        Assert.Equal(GpuChangeStatus.Failed, undo.Status);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Equal(0, FakeNvapi.SessionsOpened);
    }

    [Fact]
    public void V1_a_well_formed_record_for_a_writable_setting_is_still_undone_exactly()
    {
        Store.WriteNvidiaChange(CraftedId, Crafted("low-latency", LatencyId, 1, DrsSettingState.User(3)));
        FakeNvapi.BaseSettings[LatencyId] = new FakeNvSetting(1);

        var undo = Writer().Revert(CraftedId, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.Equal(new FakeNvSetting(3), FakeNvapi.BaseSettings[LatencyId]);
        Assert.Equal(["set 0x007BA09E=3", "save"], FakeNvapi.Writes);
    }

    [Fact]
    public void Every_record_mesura_makes_is_one_its_undo_accepts_and_a_value_it_could_not_put_back_is_not_written_over()
    {
        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(77);   // a value the header doesn't name (set by some tool)

        var refused = Writer().Apply(PreferMax);

        Assert.Equal(GpuChangeStatus.NotWritten, refused.Status);
        Assert.Contains("doesn't allow", refused.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);

        FakeNvapi.BaseSettings[PowerId] = new FakeNvSetting(5);
        var applied = Writer().Apply(PreferMax);
        Assert.True(DrsRules.IsTrustworthy(applied.Record, out var setting, out _));
        Assert.Same(DrsSettings.PowerMode, setting);
    }

    [Fact]
    public void An_unknown_or_unreadable_record_is_not_undone()
    {
        Assert.Equal(GpuChangeStatus.Failed, Writer().Revert("20261127T0300000000009Z-gpu-nvidia", apply: true).Status);
        Assert.Equal(GpuChangeStatus.Failed, Writer().Revert("../../etc", apply: true).Status);
        Store.WriteNvidiaChange("20261127T0300000000008Z-gpu-nvidia", "{ not json");
        Assert.Equal(GpuChangeStatus.Failed, Writer().Revert("20261127T0300000000008Z-gpu-nvidia", apply: true).Status);
        Assert.Empty(FakeNvapi.Writes);
    }
}
