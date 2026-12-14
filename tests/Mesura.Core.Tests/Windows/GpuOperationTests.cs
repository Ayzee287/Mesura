using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// The AMD Anti-Lag operation (0.6; the owner's decision of 2026-11-04 put it in Maximum performance): which GPUs it is for, what it refuses, how it is recorded, verified and undone through the same
/// engine as every other operation. The driver is a stand-in (<c>FakeWindows.Gpu</c>); the real writer and reader were proven on a real RX 9070 XT separately (docs/hardware-test-plan-amd-radeon.md).
/// </summary>
public sealed class GpuOperationTests
{
    private const string Id = "gpu.amd-anti-lag-on";

    private static WindowsOperation Op => WindowsCatalog.Full.ById(Id) ?? throw new InvalidOperationException(Id);

    private static GpuFeatureReading Radeon(bool enabled, int? level = 0, bool? supported = true) =>
        new(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, supported, enabled, level, null, GpuTarget.Gaming);

    private static FakeWindows Pc(GpuFeatureReading? gpu) => new() { Gpu = gpu };

    private static WindowsOpOutcome Apply(FakeWindows pc) => HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken).Single();

    [Fact]
    public void The_operation_names_one_switch_the_original_anti_lag_and_only_Maximum_performance_applies_it()
    {
        var setting = Assert.Single(Op.GpuSettings);
        Assert.Equal(new GpuSetting("amd", "antilag", true), setting);
        Assert.True(Op.NeedsElevation);
        Assert.Empty(Op.AdapterSettings);

        // The target composition (the full catalog); F5-02 (owner decision D1): the catalog this build ships holds it back, so no preset of it names Anti-Lag.
        Assert.Contains(Id, WindowsCatalog.Full.PresetById("maximum-performance")!.OperationIds);
        Assert.DoesNotContain(Id, WindowsCatalog.Full.PresetById("maximum-performance")!.OptionalIds);
        Assert.Null(WindowsCatalog.Default.ById(Id));
        Assert.All(WindowsCatalog.Default.Presets, p =>
        {
            Assert.DoesNotContain(Id, p.OperationIds);
            Assert.DoesNotContain(Id, p.OptionalIds);
        });
        Assert.All(WindowsCatalog.Full.Presets.Where(p => p.Id != "maximum-performance"), p =>
        {
            Assert.DoesNotContain(Id, p.OperationIds);
            Assert.DoesNotContain(Id, p.OptionalIds);
        });
    }

    [Fact]
    public void The_catalog_refuses_a_gpu_switch_it_does_not_write_and_a_gpu_operation_that_does_other_things()
    {
        string Operation(string extra) => $$"""
            { "kind": "Mesura.WindowsCatalog", "schemaVersion": 5, "operations": [ { "id": "a.b", "name": "A", "description": "D", "risk": "systemConfiguration", {{extra}} } ] }
            """;

        var anti = WindowsCatalog.Parse(Operation("""
            "gpu": [ { "vendor": "amd", "feature": "antilag", "enabled": true } ]
            """), includeWithheld: true);   // the declaration rules; the product refuses it (HeldBackWriterBoundaryTests)
        Assert.Single(anti.ById("a.b")!.GpuSettings);

        Assert.Contains("isn't one Mesura writes", Assert.Throws<FormatException>(() => WindowsCatalog.Parse(Operation("""
            "gpu": [ { "vendor": "amd", "feature": "antilagplus", "enabled": true } ]
            """))).Message, StringComparison.Ordinal);
        Assert.Contains("isn't one Mesura writes", Assert.Throws<FormatException>(() => WindowsCatalog.Parse(Operation("""
            "gpu": [ { "vendor": "nvidia", "feature": "antilag", "enabled": true } ]
            """))).Message, StringComparison.Ordinal);
        Assert.Contains("only GPU switches", Assert.Throws<FormatException>(() => WindowsCatalog.Parse(Operation("""
            "gpu": [ { "vendor": "amd", "feature": "antilag", "enabled": true } ],
            "registry": [ { "hive": "HKCU", "path": "Software\\X", "name": "V", "type": "dword", "value": "1" } ]
            """))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0, OperationState.NotApplied)]
    [InlineData(true, 0, OperationState.Applied)]
    [InlineData(false, 1, OperationState.Blocked)]   // Anti-Lag Next is selected: never changed
    [InlineData(true, 1, OperationState.Blocked)]    // on, but not the original: not "applied" either
    [InlineData(false, 2, OperationState.Blocked)]   // an unknown level is not guessed
    [InlineData(false, null, OperationState.Unknown)]
    public void The_state_follows_the_driver_and_only_the_original_level_counts(bool enabled, int? level, OperationState expected)
    {
        Assert.Equal(expected, WindowsEvaluator.Evaluate(Op, Pc(Radeon(enabled, level))).State);
    }

    [Fact]
    public void A_pc_without_a_radeon_or_a_card_that_does_not_offer_it_is_not_for_this_pc_and_an_unreadable_driver_is_unknown()
    {
        Assert.Equal(OperationState.Inapplicable, WindowsEvaluator.Evaluate(Op, Pc(GpuFeatureReading.None(GpuAvailability.NoAdapter))).State);
        Assert.Equal(OperationState.Inapplicable, WindowsEvaluator.Evaluate(Op, Pc(GpuFeatureReading.None(GpuAvailability.NoDriver))).State);
        Assert.Equal(OperationState.Inapplicable, WindowsEvaluator.Evaluate(Op, Pc(Radeon(false, supported: false))).State);
        Assert.Equal(OperationState.Unknown, WindowsEvaluator.Evaluate(Op, Pc(GpuFeatureReading.None(GpuAvailability.Unreadable))).State);
        Assert.Equal(OperationState.Unknown, WindowsEvaluator.Evaluate(Op, Pc(null)).State);
        Assert.Equal(OperationState.Unknown, WindowsEvaluator.Evaluate(Op, Pc(Radeon(false) with { Supported = null })).State);
        var none = WindowsEvaluator.Evaluate(Op, Pc(GpuFeatureReading.None(GpuAvailability.NoAdapter)));
        Assert.Contains("no AMD graphics adapter", none.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Applying_it_writes_the_switch_records_the_writers_record_for_the_undo_and_the_undo_puts_it_back()
    {
        var pc = Pc(Radeon(false));

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(["gpu amd antilag #0=True"], pc.Writes);
        var change = Assert.Single(outcome.Changes);
        Assert.Equal(ChangeKind.GpuFeature, change.Kind);
        Assert.Equal("amd antilag", change.Name);
        Assert.True(GpuChangeId.IsValid(change.Path), change.Path);   // the id the engine made before the write
        Assert.Equal([change.Path!], pc.GpuChangeIds);                 // and handed to the writer, which keeps its own record under it
        Assert.Equal("off", change.Before);
        Assert.Equal("on", change.After);
        Assert.Equal(OperationState.Applied, WindowsEvaluator.Evaluate(Op, pc).State);

        var reverted = HeldBackEngine.Unguarded(pc, pc).Revert([outcome]).Single();

        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal($"gpu undo {change.Path}", pc.Writes[^1]);
        Assert.False(pc.Gpu!.Enabled);
    }

    [Fact]
    public void An_operation_already_in_place_writes_nothing()
    {
        var pc = Pc(Radeon(true));

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.AlreadyApplied, outcome.Status);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void Anti_Lag_Next_or_an_unreadable_level_is_never_written_and_nothing_is_recorded()
    {
        foreach (var gpu in new[] { Radeon(false, level: 1), Radeon(false, level: null) })
        {
            var pc = Pc(gpu);

            var outcome = Apply(pc);

            Assert.NotEqual(WindowsOpStatus.Applied, outcome.Status);
            Assert.Empty(pc.Writes);
            Assert.Empty(outcome.Changes);
        }
    }

    [Fact]
    public void A_driver_that_answers_success_and_changes_nothing_fails_the_operation_and_the_writers_record_is_undone()
    {
        var pc = Pc(Radeon(false));
        pc.GpuIgnoresWrites = true;

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("doesn't report", outcome.Detail, StringComparison.Ordinal);
        Assert.Contains($"gpu undo {Assert.Single(pc.GpuChangeIds)}", pc.Writes);   // what the writer changed (Chill) goes back too
        Assert.False(pc.Gpu!.Enabled);
    }

    [Fact]
    public void A_writer_that_refuses_fails_the_operation_with_the_drivers_words_and_leaves_no_change()
    {
        var pc = Pc(Radeon(false));
        pc.GpuWriterRefuses = true;

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("refused", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(outcome.Changes);
        Assert.False(pc.Gpu!.Enabled);
    }

    // ---- 1.0 P1: the gaming GPU only (G-01) -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void P1_adds_no_gpu_write_the_catalog_still_names_one_switch_and_no_other_can_be_named()
    {
        // F5-02 (owner decision D1): the catalog this build ships has no driver write left; Anti-Lag, the one switch the catalog names, is in the full catalog only.
        Assert.DoesNotContain(WindowsCatalog.Default.Operations, o => o.GpuSettings.Count > 0);
        Assert.Contains(Id, WindowsCatalog.Full.Operations.Where(o => o.GpuSettings.Count > 0).Select(o => o.Id));
        Assert.True(GpuSetting.IsAllowed("amd", "antilag"));
        foreach (var (vendor, feature) in new[] { ("nvidia", "lowlatency"), ("nvidia", "powermode"), ("amd", "frtc"), ("amd", "sam"), ("amd", "freesync"), ("windows", "vrr") })
        {
            Assert.False(GpuSetting.IsAllowed(vendor, feature), $"{vendor} {feature}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_radeon_that_games_do_not_run_on_is_not_for_this_pc_whatever_its_switch_says(bool enabled)
    {
        var igpu = Radeon(enabled) with { GpuName = "AMD Radeon(TM) Graphics", Target = GpuTarget.NotGaming, TargetNote = "Games here run on NVIDIA GeForce RTX 3060 Laptop GPU." };

        var evaluation = WindowsEvaluator.Evaluate(Op, Pc(igpu));

        Assert.Equal(OperationState.Inapplicable, evaluation.State);
        Assert.Equal(Mesura.Core.Profiles.PlanReason.GpuRoleNotGaming, evaluation.ReasonCode);
        Assert.Contains("games here don't run on it", evaluation.Reason, StringComparison.Ordinal);
        Assert.Contains("RTX 3060", evaluation.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_radeon_whose_role_could_not_be_established_is_not_for_this_pc_and_not_merely_unread()
    {
        var unsure = Radeon(false) with { Target = GpuTarget.Unknown, TargetNote = "Couldn't tell which graphics adapter games run on." };

        var evaluation = WindowsEvaluator.Evaluate(Op, Pc(unsure));

        Assert.Equal(OperationState.Inapplicable, evaluation.State);
        Assert.Equal(Mesura.Core.Profiles.PlanReason.GpuRoleUnknown, evaluation.ReasonCode);
    }

    [Fact]
    public void The_role_is_judged_before_the_switch_so_an_igpu_without_a_level_reads_as_not_for_this_pc_not_as_unread()
    {
        // G-01: the Renoir iGPU's driver gives no Anti-Lag level; on that laptop games run on the RTX 3060. 0.9 said "unread".
        var g01 = Radeon(true, level: null) with { GpuName = "AMD Radeon(TM) Graphics", Target = GpuTarget.NotGaming };

        Assert.Equal(Mesura.Core.Profiles.PlanReason.GpuRoleNotGaming, WindowsEvaluator.Evaluate(Op, Pc(g01)).ReasonCode);
    }

    [Fact]
    public void On_the_gaming_radeon_a_level_the_driver_does_not_report_has_its_own_reason()
    {
        var evaluation = WindowsEvaluator.Evaluate(Op, Pc(Radeon(false, level: null)));

        Assert.Equal(OperationState.Unknown, evaluation.State);
        Assert.Equal(Mesura.Core.Profiles.PlanReason.GpuLevelUnreadable, evaluation.ReasonCode);
        Assert.Contains("doesn't report which Anti-Lag level", evaluation.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GpuTarget.NotGaming)]
    [InlineData(GpuTarget.Unknown)]
    public void Nothing_is_written_to_a_gpu_that_is_not_established_as_the_gaming_one(GpuTarget target)
    {
        var pc = Pc(Radeon(false) with { Target = target });

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Inapplicable, outcome.Status);
        Assert.Empty(pc.Writes);
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void The_write_itself_refuses_a_gpu_that_stopped_being_the_gaming_one_after_the_evaluation()
    {
        // The evaluations at the start of the run see the gaming Radeon; the reading the engine takes just before it writes says Windows now ranks another adapter first.
        var twin = Pc(Radeon(false));
        Apply(twin);
        var justBeforeWrite = twin.GpuReadsAtWrite!.Value - 1;
        var pc = Pc(Radeon(false));
        pc.GpuReadHook = (n, gpu) => n < justBeforeWrite ? gpu : gpu! with { Target = GpuTarget.NotGaming, TargetNote = "Games here run on NVIDIA GeForce RTX 4070." };

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("not established as the GPU games run on", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(pc.Writes);
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void A_change_made_before_1_0_on_an_igpu_is_still_undone_through_the_writers_own_record()
    {
        // 0.9 could write Anti-Lag on a Radeon iGPU beside an NVIDIA card. After 1.0 P1 the reading of that GPU says "not the gaming GPU", and the undo still puts the change back.
        var pc = Pc(Radeon(false));
        var outcome = Apply(pc);
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        pc.Gpu = pc.Gpu! with { Target = GpuTarget.NotGaming };

        var reverted = HeldBackEngine.Unguarded(pc, pc).Revert([outcome]).Single();

        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal($"gpu undo {Assert.Single(pc.GpuChangeIds)}", pc.Writes[^1]);
        Assert.False(pc.Gpu!.Enabled);
    }

    [Fact]
    public void A_record_for_another_switch_is_not_trusted_for_this_operation()
    {
        var change = new RecordedChange(ChangeKind.GpuFeature, "x", null, "20261127T0130001234567Z-gpu-antilag", "amd freesync", null, "off", "on");
        Assert.False(Op.Declares(change));
        Assert.True(Op.Declares(change with { Name = "amd antilag" }));

        // 1.0 P6: the record's id must be one of that switch's writer too, so an undo is never sent to the other maker's writer or under a made-up id.
        Assert.False(Op.Declares(change with { Name = "amd antilag", Path = "20261127T0130001234567Z-gpu-nvidia" }));
        Assert.False(Op.Declares(change with { Name = "amd antilag", Path = "id" }));
    }
}
