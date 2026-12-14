using Mesura.Core.GpuControl;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.GpuRoleRule;

/// <summary>
/// The pure rules of the NVIDIA writer (1.0 P3, research 02-C.2 and C.5): the five core settings exactly as NVIDIA's public header defines them, the values each accepts, how a reading becomes one of the
/// four states, when a write is needed, how each state is put back (never a profile reset), and the record's round trip.
/// </summary>
public sealed class NvidiaDrsTests
{
    [Fact]
    public void The_core_is_the_five_header_settings_with_their_public_ids_and_only_vsync_is_read_only()
    {
        Assert.Equal(
            [("power-mode", 0x1057EB71u, true), ("low-latency", 0x007BA09Eu, true), ("frame-limit", 0x10835002u, true), ("vsync", 0x00A879CFu, false), ("shader-cache-size", 0x00AC8497u, true)],
            DrsSettings.Core.Select(s => (s.Key, s.Id, s.Writable)));
        Assert.Equal(5u, DrsSettings.PowerMode.DriverDefault);        // OPTIMAL_POWER
        Assert.Equal(0x4000u, DrsSettings.ShaderCacheSize.DriverDefault);
        Assert.Equal(0x60925292u, DrsSettings.VerticalSync.DriverDefault); // PASSIVE
    }

    [Theory]
    [InlineData("power-mode", "PREFER_MAX", 1u)]
    [InlineData("power-mode", "prefer_max", 1u)]
    [InlineData("power-mode", "5", 5u)]
    [InlineData("power-mode", "6", null)]
    [InlineData("power-mode", "-1", null)]
    [InlineData("low-latency", "1", 1u)]
    [InlineData("low-latency", "APP_CONTROLLED", 0u)]
    [InlineData("low-latency", "256", null)]
    [InlineData("low-latency", "ultra", null)]
    [InlineData("frame-limit", "141", 141u)]
    [InlineData("frame-limit", "1023", 1023u)]
    [InlineData("frame-limit", "1024", null)]
    [InlineData("frame-limit", "0x3FF", 1023u)]
    [InlineData("shader-cache-size", "UNLIMITED", 0xFFFFFFFFu)]
    [InlineData("shader-cache-size", "0xFFFFFFFF", 0xFFFFFFFFu)]
    [InlineData("vsync", "FORCEON", 0x47814940u)]
    [InlineData("vsync", "0", null)]
    [InlineData("vsync", "1", null)]
    [InlineData("power-mode", "", null)]
    [InlineData("power-mode", "1.5", null)]
    public void A_value_is_accepted_only_as_the_header_allows_it(string key, string text, uint? expected)
    {
        Assert.Equal(expected, DrsSettings.ByKey(key)!.Parse(text));
    }

    [Fact]
    public void A_reading_becomes_one_of_the_four_states_or_none()
    {
        Assert.Equal(DrsSettingState.Absent, DrsRules.Classify(new(-160, -1, -1, false, 0), out _));
        Assert.Equal(new DrsSettingState(DrsStateKind.UserValue, 3, 0), DrsRules.Classify(new(0, 0, 0, false, 3), out _));
        Assert.Equal(new DrsSettingState(DrsStateKind.UserValue, 3, 2), DrsRules.Classify(new(0, 0, 2, false, 3), out _));
        Assert.Equal(new DrsSettingState(DrsStateKind.PredefinedHere, 5, 2), DrsRules.Classify(new(0, 0, 2, true, 5), out _));
        Assert.Equal(DrsStateKind.Inherited, DrsRules.Classify(new(0, 0, 1, false, 60), out _)!.Kind);
        Assert.Equal(DrsStateKind.Inherited, DrsRules.Classify(new(0, 0, 3, true, 60), out _)!.Kind);

        Assert.Null(DrsRules.Classify(new(-1, -1, -1, false, 0), out var error));
        Assert.Contains("ERROR", error, StringComparison.Ordinal);
        Assert.Null(DrsRules.Classify(new(0, 1, 0, false, 0), out var type));
        Assert.Contains("not a DWORD", type, StringComparison.Ordinal);
        Assert.Null(DrsRules.Classify(new(-137, -1, -1, false, 0), out var rights));
        Assert.Contains("administrator", rights, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_user_value_equal_to_the_wanted_one_is_already_set()
    {
        Assert.True(DrsRules.AlreadySet(DrsSettingState.User(1), 1));
        Assert.False(DrsRules.AlreadySet(DrsSettingState.User(5), 1));
        Assert.False(DrsRules.AlreadySet(new DrsSettingState(DrsStateKind.PredefinedHere, 1, 2), 1));   // Mesura's write makes it a user value; its undo brings the predefined one back
        Assert.False(DrsRules.AlreadySet(DrsSettingState.Absent, 5));
    }

    [Fact]
    public void A_user_value_is_written_back_and_every_other_state_is_restored_by_removing_mesuras_value_never_a_reset()
    {
        Assert.Equal(new DrsRestore(DrsRestoreKind.SetValue, 3), DrsRules.RestoreFor(DrsSettingState.User(3)));
        Assert.Equal(DrsRestoreKind.DeleteSetting, DrsRules.RestoreFor(DrsSettingState.Absent).Kind);
        Assert.Equal(DrsRestoreKind.DeleteSetting, DrsRules.RestoreFor(new DrsSettingState(DrsStateKind.PredefinedHere, 5, 2)).Kind);
        Assert.Equal(DrsRestoreKind.DeleteSetting, DrsRules.RestoreFor(new DrsSettingState(DrsStateKind.Inherited, 60, 1)).Kind);
        Assert.Equal([DrsRestoreKind.SetValue, DrsRestoreKind.DeleteSetting], Enum.GetValues<DrsRestoreKind>());   // there is no third way, and no reset
    }

    [Fact]
    public void As_written_and_as_before_compare_kind_and_value()
    {
        Assert.True(DrsRules.IsAsWritten(new DrsSettingState(DrsStateKind.UserValue, 1, 2), 1));
        Assert.False(DrsRules.IsAsWritten(new DrsSettingState(DrsStateKind.PredefinedHere, 1, 2), 1));
        Assert.False(DrsRules.IsAsWritten(null, 1));
        Assert.True(DrsRules.IsAsBefore(DrsSettingState.Absent, DrsSettingState.Absent));
        Assert.False(DrsRules.IsAsBefore(DrsSettingState.User(5), DrsSettingState.Absent));
        Assert.False(DrsRules.IsAsBefore(new DrsSettingState(DrsStateKind.PredefinedHere, 4, 2), new DrsSettingState(DrsStateKind.PredefinedHere, 5, 2)));
    }

    [Fact]
    public void The_record_round_trips_and_a_record_without_a_valid_id_or_state_is_unreadable()
    {
        var record = new NvidiaChangeRecord("20261127T0300000000001Z-gpu-nvidia", new DateTimeOffset(2026, 11, 27, 3, 0, 0, TimeSpan.Zero), "power-mode", 0x1057EB71, NvidiaChangeRecord.BaseProfile,
            "NVIDIA GeForce RTX 3080", 1, DrsSettingState.User(3), GpuChangeStatus.Applied, "ok", DrsSettingState.User(1));

        Assert.Equal(record, NvidiaChangeRecord.FromJson(record.ToJson()));
        Assert.Null(NvidiaChangeRecord.FromJson(record.ToJson().Replace("20261127T0300000000001Z-gpu-nvidia", "../evil", StringComparison.Ordinal)));
        Assert.Null(NvidiaChangeRecord.FromJson("{}"));
        Assert.Null(NvidiaChangeRecord.FromJson("not json"));
    }

    [Fact]
    public void Od6_is_prefer_max_and_low_latency_on_and_described_in_the_headers_words()
    {
        Assert.Equal([(DrsSettings.PowerMode, 1u), (DrsSettings.LowLatency, 1u)], DrsSettings.MaximumOd6);
        Assert.Equal("PREFER_MAX (1)", DrsSettings.PowerMode.Describe(1));
        Assert.Equal("1", DrsSettings.LowLatency.Describe(1));
        Assert.Contains("battery", DrsSettings.PowerMode.Note, StringComparison.Ordinal);
        Assert.Contains("Ultra has no public id", DrsSettings.LowLatency.Note, StringComparison.Ordinal);
    }
}
