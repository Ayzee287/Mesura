using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 F0, completion (F0-01): the driver-version evidence a GPU change keeps and what drift may conclude from it. A change keeps the driver version and PCI identity of the gaming adapter it
/// was read on; drift compares them with the same adapter now. Only a changed version on the same adapter makes a return to the old value "likely reset", and even that is worded as likely;
/// a missing, unreadable or other-adapter version never does. Records from 0.6 to 0.9 have no version and read as "not recorded". In-memory Windows only; nothing is written by any check.
/// </summary>
public sealed class DriftDriverEvidenceTests
{
    private const string Rtx = "10DE:2206 rev A1";
    private const string Then = "32.0.15.6636";
    private const string Later = "32.0.15.7247";

    private static GpuFeatureReading Nvidia(string? state, string? driver = Then, string? identity = Rtx, GpuTarget target = GpuTarget.Gaming) =>
        new(GpuAvailability.Available, "NVIDIA GeForce RTX 3080", 0, true, null, null, null, target, null, state, null, null, driver, identity);

    private static SetupRun Run(params WindowsOpOutcome[] steps) =>
        SetupRun.Create("20261202T140000Z-windows-apply", "windows-apply", null, "2026-12-02T14:00:00Z", "2026-12-02T14:00:01Z", [], [], steps);

    private static (FakeWindows Pc, SetupRun Run, List<RecordedChange> Journaled) PowerApplied(string? driver = Then, string? identity = Rtx)
    {
        var pc = new FakeWindows();
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent", driver, identity);
        var journaled = new List<RecordedChange>();
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.nvidia-power-max")!], TestContext.Current.CancellationToken,
            new MemoryJournal { OnRecord = journaled.Add }).Single();
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        return (pc, Run(outcome), journaled);
    }

    private static ChangeDrift Only(FakeWindows pc, SetupRun run)
    {
        var writes = pc.WriteCalls;
        var drift = Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default));
        Assert.Equal(writes, pc.WriteCalls); // reading drift never writes
        return drift;
    }

    [Fact]
    public void A_gpu_change_keeps_the_driver_version_and_identity_of_the_adapter_it_was_read_on_in_the_journal_and_the_record()
    {
        var (_, run, journaled) = PowerApplied();

        var change = Assert.Single(Assert.Single(run.WindowsSteps).Changes);
        Assert.Equal((Then, Rtx), (change.DriverVersion, change.GpuIdentity));
        Assert.Equal((Then, Rtx), (Assert.Single(journaled).DriverVersion, journaled[0].GpuIdentity)); // on disk before the write, like the rest of the change
        var back = SetupRun.FromJson(run.ToJson());
        Assert.Equal(change, Assert.Single(Assert.Single(back.WindowsSteps).Changes));
    }

    [Fact]
    public void A_change_read_without_a_known_adapter_keeps_no_version_and_its_record_has_no_such_fields()
    {
        var (_, run, _) = PowerApplied(driver: null, identity: null);

        var change = Assert.Single(Assert.Single(run.WindowsSteps).Changes);
        Assert.Null(change.DriverVersion);
        Assert.Null(change.GpuIdentity);
        Assert.DoesNotContain("driverVersion", run.ToJson(), StringComparison.OrdinalIgnoreCase); // the record stays in the 0.9 shape
        Assert.DoesNotContain("gpuIdentity", run.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string?, string?, string?, string?, DriftState, DriverEvidence> Back => new()
    {
        // recorded driver, recorded adapter, driver now, adapter now
        { Then, Rtx, Then, Rtx, DriftState.BackToBefore, DriverEvidence.Unchanged },
        { Then, Rtx, Later, Rtx, DriftState.LikelyReset, DriverEvidence.Changed },
        { Then, Rtx, Later, "10DE:2684 rev A1", DriftState.BackToBefore, DriverEvidence.OtherAdapter }, // another card's version is never compared
        { Then, Rtx, null, Rtx, DriftState.BackToBefore, DriverEvidence.Unread },
        { Then, Rtx, Later, null, DriftState.BackToBefore, DriverEvidence.Unread },
        { null, null, Later, Rtx, DriftState.BackToBefore, DriverEvidence.NotRecorded },                // a 0.6-0.9 record
        { Then, null, Later, Rtx, DriftState.BackToBefore, DriverEvidence.NotRecorded },
    };

    [Theory]
    [MemberData(nameof(Back))]
    public void A_return_to_the_old_value_is_a_likely_reset_only_when_the_same_adapters_driver_changed(string? driver, string? identity, string? now, string? nowIdentity, DriftState state, DriverEvidence kind)
    {
        var (pc, run, _) = PowerApplied(driver, identity);
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent", now, nowIdentity);

        var drift = Only(pc, run);

        Assert.Equal(state, drift.State);
        Assert.Equal(kind, drift.Driver);
        Assert.Equal(kind == DriverEvidence.Changed, drift.English.Contains("likely reset", StringComparison.Ordinal));
        if (kind == DriverEvidence.Changed)
        {
            Assert.Contains("isn't certain", drift.English, StringComparison.Ordinal); // evidence, not proof
            Assert.Contains($"{Then} → {Later}", drift.English, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("can't be told", drift.English, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_changed_driver_never_turns_a_third_value_or_a_value_still_set_into_a_reset()
    {
        var (pc, run, _) = PowerApplied();

        pc.GpuValues["nvidia power-mode"] = Nvidia("user:3", Later);
        var third = Only(pc, run);
        Assert.Equal(DriftState.ChangedExternally, third.State);
        Assert.Equal(DriverEvidence.Changed, third.Driver);
        Assert.Contains("doesn't explain a third value", third.English, StringComparison.Ordinal);

        pc.GpuValues["nvidia power-mode"] = Nvidia("user:1", Later);
        Assert.Equal(DriftState.AsSet, Only(pc, run).State);

        pc.GpuValues["nvidia power-mode"] = GpuFeatureReading.None(GpuAvailability.Unreadable, "NVAPI could not be read.");
        var unread = Only(pc, run);
        Assert.Equal(DriftState.Unreadable, unread.State);
        Assert.Null(unread.Live);
    }

    [Fact]
    public void Undo_after_a_likely_reset_writes_nothing_and_keeps_its_changed_since_protection()
    {
        var (pc, run, _) = PowerApplied();
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent", Later);
        Assert.Equal(DriftState.LikelyReset, Only(pc, run).State);
        var writes = pc.Writes.Count;

        var undo = HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert(run.WindowsSteps, new MemoryJournal()).Single();

        Assert.NotEqual(WindowsOpStatus.Reverted, undo.Status);
        Assert.Empty(undo.Changes);
        Assert.Equal(writes, pc.Writes.Count); // nothing is put back over the state the driver now has
        Assert.Equal("absent", pc.GpuValues["nvidia power-mode"].State);
        Assert.Equal(DriftState.LikelyReset, Only(pc, run).State); // and drift reads the same afterwards: nothing changed its record
    }

    [Fact]
    public void A_graphics_token_has_no_driver_evidence_and_is_never_a_likely_reset()
    {
        const string value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";
        var pc = new FakeWindows();
        pc.Registry[value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("display.windowed-optimizations-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        pc.Registry[value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");

        var drift = Only(pc, Run(outcome));

        Assert.Equal(DriftState.BackToBefore, drift.State);
        Assert.Equal(DriverEvidence.NotApplicable, drift.Driver);
        Assert.Null(ChangeDriftWords.Driver(drift));
    }
}

/// <summary>
/// 1.0 F0 (F0-01): every state of research 06 G.6 derived from fixtures for the AMD value record (the frame rate target of the variable-refresh set), and the AMD Anti-Lag group record, so
/// NVIDIA DRS (<see cref="ChangeDriftTests"/>), AMD and token records each have every state that applies to them.
/// </summary>
public sealed class AmdDriftStateTests
{
    private const string Radeon = "1002:7550 rev C0";

    private static GpuFeatureReading Amd(string? state, bool? supported = true, GpuTarget target = GpuTarget.Gaming, string? driver = "32.0.21025.1001") =>
        new(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, supported, null, null, null, target, null, state, null, null, driver, driver is null ? null : Radeon);

    public static TheoryData<string, DriftState> States => new()
    {
        { "as-set", DriftState.AsSet },
        { "back", DriftState.BackToBefore },
        { "reset", DriftState.LikelyReset },
        { "third", DriftState.ChangedExternally },
        { "unreadable", DriftState.Unreadable },
        { "no-value", DriftState.Unreadable },
        { "no-driver", DriftState.NoLongerSupported },
        { "unsupported", DriftState.NoLongerSupported },
        { "no-adapter", DriftState.NoLongerApplicable },
        { "not-gaming", DriftState.NoLongerApplicable },
        { "two-displays", DriftState.ConditionsChanged },
        { "refresh", DriftState.ConditionsChanged },
    };

    [Theory]
    [MemberData(nameof(States))]
    public void The_frame_rate_target_record_reaches_every_state_and_none_writes(string kind, DriftState expected)
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId) };
        pc.GpuValues["amd frtc"] = Amd("off");
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.amd-frtc-vrr-cap")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal("32.0.21025.1001", outcome.Changes.Single().DriverVersion);
        var run = SetupRun.Create("20261202T141000Z-windows-apply", "windows-apply", null, "s", "f", [], [], [outcome]);
        var set = pc.GpuValues["amd frtc"];
        switch (kind)
        {
            case "back": pc.GpuValues["amd frtc"] = Amd("off"); break;
            case "reset": pc.GpuValues["amd frtc"] = Amd("off", driver: "32.0.21030.2001"); break;
            case "third": pc.GpuValues["amd frtc"] = set with { State = "on:120" }; break;
            case "unreadable": pc.GpuValues["amd frtc"] = GpuFeatureReading.None(GpuAvailability.Unreadable, "ADLX did not start."); break;
            case "no-value": pc.GpuValues["amd frtc"] = Amd(null); break;
            case "no-driver": pc.GpuValues["amd frtc"] = GpuFeatureReading.None(GpuAvailability.NoDriver); break;
            case "unsupported": pc.GpuValues["amd frtc"] = Amd("on:138", supported: false); break;
            case "no-adapter": pc.GpuValues["amd frtc"] = GpuFeatureReading.None(GpuAvailability.NoAdapter); break;
            case "not-gaming": pc.GpuValues["amd frtc"] = Amd("on:138", target: GpuTarget.NotGaming, driver: null); break;
            case "two-displays": pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] }; break;
            case "refresh": pc.DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId, 120); break;
        }

        var writes = pc.WriteCalls;
        var drift = Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default));

        Assert.Equal(expected, drift.State);
        Assert.Equal(writes, pc.WriteCalls);
        if (expected is DriftState.Unreadable or DriftState.NoLongerSupported or DriftState.NoLongerApplicable)
        {
            Assert.Null(drift.Live); // never "off", never "default"
        }
    }

    [Fact]
    public void The_anti_lag_group_record_reads_back_and_likely_reset_with_its_own_adapters_driver()
    {
        var pc = new FakeWindows { Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, false, 0, null, GpuTarget.Gaming, DriverVersion: "32.0.21025.1001", GpuIdentity: Radeon) };
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.amd-anti-lag-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        var run = SetupRun.Create("20261202T142000Z-windows-apply", "windows-apply", null, "s", "f", [], [], [outcome]);

        pc.Gpu = pc.Gpu! with { Enabled = false };
        Assert.Equal(DriftState.BackToBefore, Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default)).State);
        pc.Gpu = pc.Gpu! with { DriverVersion = "32.0.21030.2001" };
        Assert.Equal(DriftState.LikelyReset, Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default)).State);
    }
}

/// <summary>
/// 1.0 F0 (F0-01): records written by 0.6 to 0.9, in their own JSON, read into a defined drift state or "unknown", never an exception, and never a likely reset (they have no driver version).
/// </summary>
public sealed class OldRecordDriftTests
{
    // 0.6 to 0.9: the engine recorded an Anti-Lag change after the write, under the writer's millisecond id; no dc/token/driver fields.
    private const string AntiLag06 = """
        {
          "kind": "Mesura.SetupRun",
          "schemaVersion": 1,
          "id": "20261104T120000Z-windows-apply",
          "operation": "windows-apply",
          "profileName": null,
          "startedUtc": "2026-11-04T12:00:00.0000000Z",
          "finishedUtc": "2026-11-04T12:00:01.0000000Z",
          "apps": [],
          "config": [],
          "windows": [
            {
              "operationId": "gpu.amd-anti-lag-on",
              "name": "Turn on AMD Radeon Anti-Lag",
              "status": "Applied",
              "detail": "Applied.",
              "activation": "Immediate",
              "changes": [
                {
                  "kind": "GpuFeature",
                  "target": "AMD Radeon RX 9070 XT: Anti-Lag",
                  "hive": null,
                  "path": "20261104T120000123Z-gpu-antilag",
                  "name": "amd antilag",
                  "registryKind": null,
                  "before": "off",
                  "after": "on",
                  "writtenKind": null,
                  "keyCreated": false,
                  "userSid": null,
                  "scheme": null,
                  "needsElevation": true
                }
              ],
              "ok": true
            }
          ],
          "steps": null
        }
        """;

    // 0.8: an interrupted run recovered into a record (registry only).
    private const string Interrupted08 = """
        {
          "kind": "Mesura.SetupRun",
          "schemaVersion": 1,
          "id": "20261120T120000Z-windows-apply-interrupted",
          "operation": "windows-apply",
          "profileName": null,
          "startedUtc": "2026-11-20T12:00:00.0000000Z",
          "finishedUtc": "2026-11-20T12:05:00.0000000Z",
          "apps": [],
          "config": [],
          "windows": [
            {
              "operationId": "interface.menu-show-delay",
              "name": "Open submenus faster",
              "status": "Applied",
              "detail": "Interrupted: Mesura stopped before this run finished. 1 of 1 change(s) were found in place.",
              "activation": "SignOut",
              "changes": [
                { "kind": "Registry", "target": "HKCU\\Control Panel\\Desktop\\MenuShowDelay", "hive": "HKCU", "path": "Control Panel\\Desktop", "name": "MenuShowDelay",
                  "registryKind": "String", "before": "400", "after": "200", "writtenKind": "String", "keyCreated": false, "userSid": null, "scheme": null, "dc": false, "needsElevation": false }
              ],
              "ok": true
            }
          ],
          "steps": null,
          "interrupted": true
        }
        """;

    [Theory]
    [InlineData(true, false, DriftState.AsSet)]
    [InlineData(false, false, DriftState.BackToBefore)]
    [InlineData(null, false, DriftState.Unreadable)]
    [InlineData(true, true, DriftState.NoLongerApplicable)]
    public void An_anti_lag_record_from_06_reads_into_a_defined_state_with_no_driver_evidence(bool? enabled, bool otherGpu, DriftState expected)
    {
        var run = SetupRun.FromJson(AntiLag06);
        var pc = new FakeWindows
        {
            Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, enabled, 0, null, otherGpu ? GpuTarget.NotGaming : GpuTarget.Gaming,
                DriverVersion: "32.0.21030.2001", GpuIdentity: "1002:7550 rev C0"),
        };

        Assert.True(ChangeDriftModel.HasDriftableChanges(run));
        var drift = Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default));

        Assert.Equal(expected, drift.State);
        Assert.Equal(DriverEvidence.NotRecorded, drift.Driver); // a version now is never compared with one that wasn't kept
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void An_interrupted_08_record_and_a_damaged_gpu_entry_read_without_an_exception()
    {
        var interrupted = SetupRun.FromJson(Interrupted08);
        Assert.True(interrupted.WasInterrupted);
        Assert.False(ChangeDriftModel.HasDriftableChanges(interrupted));
        Assert.Empty(ChangeDriftModel.ForRun(interrupted, new FakeWindows(), WindowsCatalog.Default));

        var damaged = SetupRun.FromJson(AntiLag06.Replace("\"name\": \"amd antilag\"", "\"name\": null", StringComparison.Ordinal));
        var drift = Assert.Single(ChangeDriftModel.ForRun(damaged, new FakeWindows(), WindowsCatalog.Default));
        Assert.Equal(DriftState.Unknown, drift.State);

        var unknownSetting = SetupRun.FromJson(AntiLag06.Replace("\"name\": \"amd antilag\"", "\"name\": \"amd chill\"", StringComparison.Ordinal));
        Assert.Equal(DriftState.Unknown, Assert.Single(ChangeDriftModel.ForRun(unknownSetting, new FakeWindows(), WindowsCatalog.Default)).State);
    }
}

/// <summary>1.0 F0 (F0-01): Activity and <c>mesura history show</c> take their words from one mapping, so the same drift is the same state in both, and a cause appears only with evidence.</summary>
public sealed class DriftWordsTests
{
    private static ChangeDrift Drift(DriftState state, DriverEvidence driver = DriverEvidence.NotRecorded, DriftEvidence? evidence = null) =>
        new("gpu.nvidia-power-max", new RecordedChange(ChangeKind.GpuFeature, "NVIDIA: power", null, "20261202T1500000000001Z-gpu-nvidia", "nvidia power-mode", null, "absent", "user:1"),
            state, null, [], $"NVIDIA: power: {state}", driver, evidence);

    [Fact]
    public void The_window_key_and_the_command_line_line_name_the_same_state_for_every_state()
    {
        foreach (var state in Enum.GetValues<DriftState>())
        {
            var drift = Drift(state, DriverEvidence.Changed, new DriftEvidence("1", "2"));
            Assert.Equal($"Drift.{state}", ChangeDriftWords.State(drift).Key);
            Assert.StartsWith($"  [{state}] ", ChangeDriftWords.CommandLine(drift), StringComparison.Ordinal);
        }

        Assert.Equal(["1", "2"], ChangeDriftWords.State(Drift(DriftState.LikelyReset, DriverEvidence.Changed, new DriftEvidence("1", "2"))).Args);
    }

    [Theory]
    [InlineData(DriverEvidence.Unchanged, "Drift.Driver.Unchanged")]
    [InlineData(DriverEvidence.Unread, "Drift.Driver.Unread")]
    [InlineData(DriverEvidence.OtherAdapter, "Drift.Driver.OtherAdapter")]
    [InlineData(DriverEvidence.NotRecorded, "Drift.Driver.NotRecorded")]
    [InlineData(DriverEvidence.NotApplicable, null)]
    public void The_driver_note_is_shown_beside_a_return_to_the_old_value_only(DriverEvidence driver, string? key)
    {
        Assert.Equal(key, ChangeDriftWords.Driver(Drift(DriftState.BackToBefore, driver, new DriftEvidence("1", "1")))?.Key);
        foreach (var other in Enum.GetValues<DriftState>().Where(s => s != DriftState.BackToBefore))
        {
            Assert.Null(ChangeDriftWords.Driver(Drift(other, driver)));
        }
    }
}

/// <summary>
/// 1.0 F0 (F0-05): the pure settlement of a writer record after recovery, and the engine reading it rests on: only a value read clearly at its state from before is "not made"; a reading
/// that fails (no driver, ADLX or NVAPI unavailable) is "can't tell", so a record is never settled on it.
/// </summary>
public sealed class RecoverySettlementTests
{
    private const string Id = "20261202T1600000000001Z-gpu-nvidia";
    private const string Stamp = "2026-12-02T16:05:00Z";

    private static RecordedChange Journaled(string id = Id, string name = "nvidia power-mode") =>
        new(ChangeKind.GpuFeature, "NVIDIA: power", null, id, name, null, "absent", "user:1");

    private static string Nvidia(GpuChangeStatus status, string id = Id) =>
        new NvidiaChangeRecord(id, DateTimeOffset.Parse("2026-12-02T16:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "power-mode", 0x1057EB71, NvidiaChangeRecord.BaseProfile,
            "NVIDIA GeForce RTX 3080", 1, DrsSettingState.Absent, status, "Recorded before the write.", null).ToJson();

    [Fact]
    public void Written_becomes_not_written_with_its_before_image_kept_and_settling_again_changes_nothing()
    {
        var first = RecoverySettlement.Settle(Journaled(), Nvidia(GpuChangeStatus.Written), Stamp);

        Assert.Equal(VendorSettlementOutcome.Settled, first.Outcome);
        var settled = NvidiaChangeRecord.FromJson(first.Json!)!;
        Assert.Equal(GpuChangeStatus.NotWritten, settled.Status);
        Assert.Equal(DrsSettingState.Absent, settled.Before);
        Assert.Null(settled.After);
        Assert.Contains(Stamp, settled.Detail, StringComparison.Ordinal);

        var again = RecoverySettlement.Settle(Journaled(), first.Json, Stamp);
        Assert.Equal(VendorSettlementOutcome.AlreadySettled, again.Outcome);
        Assert.Null(again.Json);
    }

    [Fact]
    public void Amd_sam_and_freesync_settle_and_anti_lag_and_the_frame_rate_target_stay_for_undo()
    {
        string Amd(GpuFeature feature, string word) => new GpuChangeRecord($"20261202T1600000000001Z-gpu-{word}", DateTimeOffset.UnixEpoch, "AMD", feature, "AMD Radeon RX 9070 XT", 1, null,
            feature == GpuFeature.FreeSync ? 0 : null, true, new GpuFeatureState(true, false), new Dictionary<string, GpuFeatureState>(), GpuChangeStatus.Written, "Recorded before the write.", null, null).ToJson();
        RecordedChange Change(string word, string name) => Journaled($"20261202T1600000000001Z-gpu-{word}", $"amd {name}") with { Before = "off", After = "on" };

        Assert.Equal(VendorSettlementOutcome.Settled, RecoverySettlement.Settle(Change("smartaccessmemory", "sam"), Amd(GpuFeature.SmartAccessMemory, "smartaccessmemory"), Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.Settled, RecoverySettlement.Settle(Change("freesync", "freesync"), Amd(GpuFeature.FreeSync, "freesync"), Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.LeftForUndo, RecoverySettlement.Settle(Change("antilag", "antilag"), Amd(GpuFeature.AntiLag, "antilag"), Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.LeftForUndo, RecoverySettlement.Settle(Change("frameratetarget", "frtc"), Amd(GpuFeature.FrameRateTarget, "frameratetarget"), Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.Mismatch, RecoverySettlement.Settle(Change("smartaccessmemory", "freesync"), Amd(GpuFeature.SmartAccessMemory, "smartaccessmemory"), Stamp).Outcome);
    }

    [Fact]
    public void Anything_that_isnt_a_readable_matching_written_record_produces_nothing_to_write()
    {
        Assert.Equal(VendorSettlementOutcome.NoRecord, RecoverySettlement.Settle(Journaled(), null, Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.Unreadable, RecoverySettlement.Settle(Journaled(), "{", Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.Unreadable, RecoverySettlement.Settle(Journaled(), Nvidia(GpuChangeStatus.Written, "20261202T1600000000002Z-gpu-nvidia"), Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.Unreadable, RecoverySettlement.Settle(Journaled() with { Kind = ChangeKind.Registry }, Nvidia(GpuChangeStatus.Written), Stamp).Outcome);
        Assert.Equal(VendorSettlementOutcome.Mismatch, RecoverySettlement.Settle(Journaled(name: "nvidia low-latency"), Nvidia(GpuChangeStatus.Written), Stamp).Outcome);
        foreach (var status in new[] { GpuChangeStatus.Applied, GpuChangeStatus.NotConfirmed, GpuChangeStatus.Failed, GpuChangeStatus.RestartNeeded, GpuChangeStatus.RevertIncomplete })
        {
            var kept = RecoverySettlement.Settle(Journaled(), Nvidia(status), Stamp);
            Assert.Equal(VendorSettlementOutcome.KeptStatus, kept.Outcome);
            Assert.Null(kept.Json);
        }
    }

    [Theory]
    [InlineData("absent", ChangeState.NotMade)]
    [InlineData("user:1", ChangeState.InPlace)]
    [InlineData("user:3", ChangeState.Other)]
    [InlineData("unreadable", ChangeState.Other)]
    [InlineData("no-driver", ChangeState.Other)]
    [InlineData("target-unknown", ChangeState.NotMade)]
    public void The_engine_calls_a_gpu_change_not_made_only_on_a_clear_reading_of_the_state_from_before(string now, ChangeState expected)
    {
        var pc = new FakeWindows();
        pc.GpuValues["nvidia power-mode"] = now switch
        {
            "unreadable" => GpuFeatureReading.None(GpuAvailability.Unreadable, "NVAPI could not be read."),
            "no-driver" => GpuFeatureReading.None(GpuAvailability.NoDriver),
            "target-unknown" => new GpuFeatureReading(GpuAvailability.Available, "NVIDIA", 0, true, null, null, null, GpuTarget.Unknown, null, "absent"),
            _ => new GpuFeatureReading(GpuAvailability.Available, "NVIDIA", 0, true, null, null, null, GpuTarget.Gaming, null, now),
        };

        Assert.Equal(expected, HeldBackEngine.Unguarded(pc, pc).Check(Journaled()));
        Assert.Empty(pc.Writes);
    }
}
