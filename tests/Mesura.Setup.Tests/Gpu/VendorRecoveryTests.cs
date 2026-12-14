using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F0 (F0-05; P7 D5): recovery settles the NVIDIA writer's own record of a change it finds never made. The crash is reproduced on disk exactly: the real writer runs against the fake NVAPI,
/// the record it kept before touching the driver (Written) is put back as the process left it, and the engine's journal entry (journal-first) names it. Then the real <see cref="RunRecovery"/>
/// runs over the temporary history. Where a change stands comes from the fake driver's own state. Nothing touches a real driver.
/// </summary>
[Collection("fake-nvapi")]
public sealed class NvidiaRecoverySettlementTests : IDisposable
{
    private const uint PowerId = 0x1057EB71;
    private const uint LatencyId = 0x007BA09E;
    private const string RunId = "20261202T120000Z-windows-apply";
    private static readonly DateTimeOffset Started = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-vendor-recovery-").FullName;
    private long _tick;

    public NvidiaRecoverySettlementTests() => FakeNvapi.Reset();

    public void Dispose()
    {
        FakeNvapi.Reset();
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private NvidiaDrsWriter Writer() =>
        new(Store, static () => FakeNvapi.EntryPoints(), () => GpuRoles.Assess([new GpuAdapterFact("N", "NVIDIA GeForce RTX 3080", DrsSettings.NvidiaVendorId, 0x2206, 0xA1, false, true, "32.0.15.6636", 0)], null, ["N"]),
            () => new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero).AddTicks(++_tick));

    private static RecordedChange Journaled(string id, string feature = "power-mode", string before = "absent", string after = "user:1") =>
        new(ChangeKind.GpuFeature, $"NVIDIA GeForce RTX 3080: {feature}", null, id, $"nvidia {feature}", null, before, after) { DriverVersion = "32.0.15.6636", GpuIdentity = "10DE:2206 rev A1" };

    /// <summary>
    /// The disk as a crash leaves it: the engine's journal entry, then the writer's record kept before the driver was touched (Written), and the driver with (or without) the value.
    /// The real writer makes the record; the crash is the record put back to what it was at the moment of the write.
    /// </summary>
    private string CrashAfterRecord(string id, bool driverTookIt, DrsSettingDefinition? setting = null, uint value = 1)
    {
        var journal = new RunJournalFile(Store, RunId, "windows-apply", Started);
        journal.Record("gpu.nvidia-power-max", "NVIDIA power", Activation.Immediate, Journaled(id, (setting ?? DrsSettings.PowerMode).Key, after: $"user:{value}"));
        string? atWrite = null;
        FakeNvapi.OnSet = () => atWrite ??= Store.ReadNvidiaChange(id);
        FakeNvapi.IgnoresWrites = !driverTookIt;
        _ = Writer().Apply(new NvidiaChange(setting ?? DrsSettings.PowerMode, value), id);
        FakeNvapi.OnSet = null;
        FakeNvapi.IgnoresWrites = false;
        Assert.NotNull(atWrite);
        Store.WriteNvidiaChange(id, atWrite!); // the process died here
        Assert.Equal(GpuChangeStatus.Written, Record(id).Status);
        return id;
    }

    private NvidiaChangeRecord Record(string id) => NvidiaChangeRecord.FromJson(Store.ReadNvidiaChange(id)!)!;

    /// <summary>Where a journaled change stands, from the fake driver: the value written is in place, the state from before (absent) is "not made", anything else can't be told.</summary>
    private static ChangeState Driver(RecordedChange change)
    {
        var id = change.Name == "nvidia low-latency" ? LatencyId : PowerId;
        return !FakeNvapi.BaseSettings.TryGetValue(id, out var now) ? ChangeState.NotMade
            : $"user:{now.Value}" == change.After ? ChangeState.InPlace
            : ChangeState.Other;
    }

    private RecoveryReport Recover(Func<RecordedChange, ChangeState>? check = null) =>
        RunRecovery.Recover(Store, check ?? Driver, (_, _) => false, () => Started.AddMinutes(5));

    [Fact]
    public void A_crash_after_the_journal_and_the_record_leaves_the_record_not_written_after_recovery()
    {
        var id = CrashAfterRecord("20261202T1200000000001Z-gpu-nvidia", driverTookIt: false);
        var writes = FakeNvapi.Writes.Count;

        var report = Recover();

        var run = Assert.Single(report.Recovered);
        Assert.Null(run.Record);                                // nothing left to undo
        Assert.Equal(new RunJournalFindings(0, 1, 0, 0), run.Findings);
        Assert.False(Store.HasJournal(RunId));
        var settled = Assert.Single(run.Vendor!);
        Assert.Equal(VendorSettlementOutcome.Settled, settled.Outcome);
        Assert.Equal(1, run.VendorSettled);
        var record = Record(id);
        Assert.Equal(GpuChangeStatus.NotWritten, record.Status);
        Assert.Contains("Settled by recovery", record.Detail, StringComparison.Ordinal);
        Assert.Contains("absent", record.Detail, StringComparison.Ordinal);
        Assert.Equal(DrsSettingState.Absent, record.Before);  // the exact state from before is kept
        Assert.Equal(writes, FakeNvapi.Writes.Count);           // recovery never touched the driver
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(PowerId));
    }

    [Fact]
    public void A_change_the_driver_took_stays_written_in_the_runs_record_and_undo_puts_it_back()
    {
        var id = CrashAfterRecord("20261202T1200000000002Z-gpu-nvidia", driverTookIt: true);

        var run = Assert.Single(Recover().Recovered);

        Assert.Equal(new RunJournalFindings(1, 0, 0, 0), run.Findings);
        Assert.Empty(run.Vendor!);                               // only never-made changes are settled
        Assert.Equal(GpuChangeStatus.Written, Record(id).Status); // in place: never marked anything by recovery
        var history = SetupRun.FromJson(Store.ReadRunRecord(RunId + RunJournal.RecoveredSuffix)!);
        Assert.True(history.WasInterrupted);
        Assert.Equal(id, Assert.Single(Assert.Single(history.WindowsSteps).Changes).Path); // the run's record still names the writer's record

        var undo = Writer().Revert(id, apply: true);
        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(PowerId));
    }

    [Fact]
    public void A_change_that_cant_be_read_is_never_settled_and_stays_for_undo()
    {
        var id = CrashAfterRecord("20261202T1200000000003Z-gpu-nvidia", driverTookIt: false);
        var bytes = File.ReadAllBytes(Path.Combine(Store.NvidiaFolder, id + ".json"));

        var run = Assert.Single(Recover(_ => ChangeState.Other).Recovered); // the driver couldn't be read at recovery

        Assert.Equal(new RunJournalFindings(0, 0, 1, 0), run.Findings);
        Assert.Empty(run.Vendor!);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(Store.NvidiaFolder, id + ".json"))); // untouched
        Assert.NotNull(Store.ReadRunRecord(RunId + RunJournal.RecoveredSuffix));                  // kept for undo, which reads again
    }

    [Fact]
    public void Recovery_that_fails_to_settle_keeps_the_journal_and_the_next_pass_settles_it_once()
    {
        var id = CrashAfterRecord("20261202T1200000000004Z-gpu-nvidia", driverTookIt: false);
        var path = Path.Combine(Store.NvidiaFolder, id + ".json");
        File.SetAttributes(path, FileAttributes.ReadOnly); // the record can't be replaced on this pass

        var first = Recover();

        Assert.Empty(first.Recovered);
        Assert.Contains(first.Problems, p => p.Contains(RunId, StringComparison.Ordinal));
        Assert.True(Store.HasJournal(RunId));                    // nothing lost: the journal stays for the next pass
        Assert.Equal(GpuChangeStatus.Written, Record(id).Status); // and nothing was marked

        File.SetAttributes(path, FileAttributes.Normal);
        var second = Recover();
        Assert.Equal(VendorSettlementOutcome.Settled, Assert.Single(Assert.Single(second.Recovered).Vendor!).Outcome);
        Assert.Equal(GpuChangeStatus.NotWritten, Record(id).Status);
        Assert.False(Store.HasJournal(RunId));

        var third = Recover();                                    // repeating finds nothing and changes nothing
        Assert.Empty(third.Recovered);
        Assert.Equal(GpuChangeStatus.NotWritten, Record(id).Status);
    }

    [Fact]
    public void A_record_recovery_has_already_settled_is_left_as_it_is_by_a_second_journal_naming_it()
    {
        var id = CrashAfterRecord("20261202T1200000000005Z-gpu-nvidia", driverTookIt: false);
        _ = Recover();
        var settled = Store.ReadNvidiaChange(id);

        // A second journal (a duplicate entry, a copy) naming the same record.
        var again = new RunJournalFile(Store, "20261202T120500Z-windows-apply", "windows-apply", Started.AddMinutes(5));
        again.Record("gpu.nvidia-power-max", "NVIDIA power", Activation.Immediate, Journaled(id));
        again.Record("gpu.nvidia-power-max", "NVIDIA power", Activation.Immediate, Journaled(id));
        var run = Assert.Single(Recover().Recovered);

        Assert.Equal(VendorSettlementOutcome.AlreadySettled, Assert.Single(run.Vendor!).Outcome); // one decision per record, however often it is named
        Assert.Equal(settled, Store.ReadNvidiaChange(id));
    }

    [Fact]
    public void Undo_after_recovery_has_nothing_to_put_back_and_a_new_apply_works_under_a_new_id()
    {
        var id = CrashAfterRecord("20261202T1200000000006Z-gpu-nvidia", driverTookIt: false);
        _ = Recover();
        FakeNvapi.Writes.Clear();

        var undo = Writer().Revert(id, apply: true);
        Assert.Equal(GpuChangeStatus.NotWritten, undo.Status);
        Assert.Empty(FakeNvapi.Writes);

        Assert.Equal(GpuChangeStatus.Failed, Writer().Apply(new NvidiaChange(DrsSettings.PowerMode, 1), id).Status); // a record is never overwritten
        var applied = Writer().Apply(new NvidiaChange(DrsSettings.PowerMode, 1), "20261202T1201000000001Z-gpu-nvidia");
        Assert.Equal(GpuChangeStatus.Applied, applied.Status);
        Assert.Equal(GpuChangeStatus.NotWritten, Record(id).Status); // the settled record stays as history
    }

    [Fact]
    public void Of_a_two_record_set_only_the_half_never_made_is_settled()
    {
        // The variable-refresh set and the OD-6 pair write two records under one run; here the process died after the first half reached the driver.
        var power = CrashAfterRecord("20261202T1200000000007Z-gpu-nvidia", driverTookIt: true);
        var latency = "20261202T1200000000008Z-gpu-nvidia";
        string? atWrite = null;
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.nvidia-latency", "NVIDIA latency", Activation.Immediate, Journaled(latency, "low-latency"));
        FakeNvapi.OnSet = () => atWrite ??= Store.ReadNvidiaChange(latency);
        FakeNvapi.IgnoresWrites = true;
        _ = Writer().Apply(new NvidiaChange(DrsSettings.LowLatency, 1), latency);
        FakeNvapi.OnSet = null;
        FakeNvapi.IgnoresWrites = false;
        Store.WriteNvidiaChange(latency, atWrite!);

        var run = Assert.Single(Recover().Recovered);

        Assert.Equal(new RunJournalFindings(1, 1, 0, 0), run.Findings);
        Assert.Equal(latency, Assert.Single(run.Vendor!).RecordId);
        Assert.Equal(GpuChangeStatus.Written, Record(power).Status);
        Assert.Equal(GpuChangeStatus.NotWritten, Record(latency).Status);
        var history = SetupRun.FromJson(Store.ReadRunRecord(RunId + RunJournal.RecoveredSuffix)!);
        Assert.Equal([power], history.WindowsSteps.SelectMany(s => s.Changes).Select(c => c.Path)); // history and records agree
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("crafted-setting")]
    [InlineData("other-setting")]
    [InlineData("no-record")]
    public void A_record_that_is_missing_unreadable_or_names_something_else_is_never_touched(string kind)
    {
        const string id = "20261202T1200000000009Z-gpu-nvidia";
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.nvidia-power-max", "NVIDIA power", Activation.Immediate, Journaled(id));
        var written = new NvidiaChangeRecord(id, Started, "power-mode", PowerId, NvidiaChangeRecord.BaseProfile, "NVIDIA GeForce RTX 3080", 1, DrsSettingState.Absent, GpuChangeStatus.Written, "Recorded before the write.", null);
        var json = kind switch
        {
            "garbage" => "{ not json",
            "crafted-setting" => (written with { SettingId = 0x12345678 }).ToJson(),
            "other-setting" => (written with { Setting = "low-latency", SettingId = LatencyId }).ToJson(),
            _ => null,
        };
        if (json is not null)
        {
            Store.WriteNvidiaChange(id, json);
        }

        var vendor = Assert.Single(Assert.Single(Recover().Recovered).Vendor!);

        Assert.Equal(kind switch { "no-record" => VendorSettlementOutcome.NoRecord, "other-setting" => VendorSettlementOutcome.Mismatch, _ => VendorSettlementOutcome.Unreadable }, vendor.Outcome);
        Assert.Equal(json, Store.ReadNvidiaChange(id)); // left exactly as it was (or still absent)
    }

    [Theory]
    [InlineData(GpuChangeStatus.Applied)]
    [InlineData(GpuChangeStatus.Failed)]
    [InlineData(GpuChangeStatus.NotConfirmed)]
    [InlineData(GpuChangeStatus.RevertIncomplete)]
    public void A_finished_outcome_is_kept_as_recorded_never_rewritten_as_not_written(GpuChangeStatus status)
    {
        const string id = "20261202T1200000000010Z-gpu-nvidia";
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.nvidia-power-max", "NVIDIA power", Activation.Immediate, Journaled(id));
        var json = new NvidiaChangeRecord(id, Started, "power-mode", PowerId, NvidiaChangeRecord.BaseProfile, "NVIDIA GeForce RTX 3080", 1, DrsSettingState.Absent, status, "finished", null).ToJson();
        Store.WriteNvidiaChange(id, json);

        var vendor = Assert.Single(Assert.Single(Recover().Recovered).Vendor!);

        Assert.Equal(VendorSettlementOutcome.KeptStatus, vendor.Outcome);
        Assert.Equal(json, Store.ReadNvidiaChange(id));
    }
}

/// <summary>
/// 1.0 F0 (F0-05) for AMD, against the fake ADLX: SAM and FreeSync records are settled like NVIDIA's; an Anti-Lag or frame-rate-target record stays Written because those writes can move
/// settings beside the switch (Chill, Boost, Enhanced Sync, the target's value) that recovery's reading doesn't cover, and the writer's own undo then reads all of it.
/// </summary>
[Collection("fake-adlx")]
public sealed class AmdRecoverySettlementTests : IDisposable
{
    private const string RunId = "20261202T130000Z-windows-apply";
    private static readonly DateTimeOffset Started = new(2026, 12, 2, 13, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-amd-recovery-").FullName;
    private long _tick;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SetupStore Store => new(_dir, legacyRoot: null);

    private AmdGpuChanger Changer() =>
        new(Store, static () => FakeAdlx.EntryPoints(), () => new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero).AddMilliseconds(++_tick),
            () => GpuRoles.Assess([new GpuAdapterFact("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, 0xC0, false, true, "32.0.21025.1001", 0)], null, ["A"]));

    private static FakeGpu Radeon(string feature, bool on)
    {
        var gpu = new FakeGpu { Name = "AMD Radeon RX 9070 XT", DeviceId = "7550", AntiLagLevel = 0 };
        gpu.Features["antilag"] = new FakeFeature(Enabled: false);
        gpu.Features["chill"] = new FakeFeature(Enabled: true);
        gpu.Features[feature] = new FakeFeature(Enabled: on, WriteTakes: false); // the driver never takes it: the state a crash before the write leaves
        return gpu;
    }

    /// <summary>The real writer's record as it stood when the driver was about to be touched, put back as a crash leaves it, with the engine's journal entry naming it.</summary>
    private string CrashAfterRecord(GpuFeature feature, string word, string name)
    {
        var id = $"20261202T1300000000001Z-gpu-{word}";
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.amd", "AMD", Activation.Immediate,
            new RecordedChange(ChangeKind.GpuFeature, $"AMD Radeon RX 9070 XT: {name}", null, id, $"amd {name}", null, "off", "on"));
        string? atWrite = null;
        FakeAdlx.BeforeWrite = () => atWrite ??= Store.ReadGpuChange(id);
        _ = Changer().Apply(new AmdChange(feature, 0, feature == GpuFeature.FreeSync ? 0 : null, true), id);
        FakeAdlx.BeforeWrite = null;
        Assert.NotNull(atWrite);
        Store.WriteGpuChange(id, atWrite!);
        Assert.Equal(GpuChangeStatus.Written, GpuChangeRecord.FromJson(Store.ReadGpuChange(id)!)!.Status);
        return id;
    }

    private RecoveryReport Recover() => RunRecovery.Recover(Store, _ => ChangeState.NotMade, (_, _) => false, () => Started.AddMinutes(5));

    [Fact]
    public void A_sam_record_left_by_a_crash_is_not_written_after_recovery()
    {
        FakeAdlx.Reset(Radeon("sam", on: false));
        var id = CrashAfterRecord(GpuFeature.SmartAccessMemory, "smartaccessmemory", GpuSetting.SmartAccessMemory);
        var writes = FakeAdlx.Writes.Count;

        var vendor = Assert.Single(Assert.Single(Recover().Recovered).Vendor!);

        Assert.Equal(VendorSettlementOutcome.Settled, vendor.Outcome);
        var record = GpuChangeRecord.FromJson(Store.ReadGpuChange(id)!)!;
        Assert.Equal(GpuChangeStatus.NotWritten, record.Status);
        Assert.False(record.Before.Enabled);
        Assert.Equal(writes, FakeAdlx.Writes.Count);
        Assert.Equal(GpuChangeStatus.NotWritten, Changer().Revert(id, apply: true).Status); // undo afterwards: nothing to do
    }

    [Theory]
    [InlineData(GpuFeature.AntiLag, "antilag", GpuSetting.AntiLag)]
    [InlineData(GpuFeature.FrameRateTarget, "frameratetarget", GpuSetting.FrameRateTarget)]
    public void An_anti_lag_or_frame_rate_target_record_stays_written_and_the_writers_undo_settles_it(GpuFeature feature, string word, string name)
    {
        FakeAdlx.Reset(Radeon(name == GpuSetting.FrameRateTarget ? "frtc" : "antilag", on: false));
        if (feature == GpuFeature.FrameRateTarget)
        {
            FakeAdlx.Gpus[0].FrtcFps = 120;
        }

        var id = feature == GpuFeature.FrameRateTarget ? CrashAfterFrtc() : CrashAfterRecord(feature, word, name);
        var bytes = Store.ReadGpuChange(id);

        var vendor = Assert.Single(Assert.Single(Recover().Recovered).Vendor!);

        Assert.Equal(VendorSettlementOutcome.LeftForUndo, vendor.Outcome);
        Assert.Contains($"mesura gpu amd undo {id} --apply", vendor.Note, StringComparison.Ordinal);
        Assert.Equal(bytes, Store.ReadGpuChange(id));                                        // never marked on a partial reading
        Assert.Equal(GpuChangeStatus.Reverted, Changer().Revert(id, apply: true).Status);   // the writer reads the whole group and settles it
    }

    private string CrashAfterFrtc()
    {
        const string id = "20261202T1300000000001Z-gpu-frameratetarget";
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.amd-frtc", "AMD FRTC", Activation.Immediate,
            new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: frtc", null, id, "amd frtc", null, "off", "on:141"));
        string? atWrite = null;
        FakeAdlx.BeforeWrite = () => atWrite ??= Store.ReadGpuChange(id);
        _ = Changer().Apply(new AmdChange(GpuFeature.FrameRateTarget, 0, null, true, 141), id);
        FakeAdlx.BeforeWrite = null;
        Store.WriteGpuChange(id, atWrite!);
        return id;
    }

    [Fact]
    public void A_record_from_06_with_a_millisecond_id_is_read_and_left_for_undo()
    {
        // 0.6 to 0.9: Anti-Lag only, the writer's own id in milliseconds, recorded after the write.
        const string id = "20261104T120000123Z-gpu-antilag";
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.amd-anti-lag-on", "Anti-Lag", Activation.Immediate,
            new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, id, "amd antilag", null, "off", "on"));
        const string legacy = """
            {
              "Id": "20261104T120000123Z-gpu-antilag",
              "CreatedUtc": "2026-11-04T12:00:00.123+00:00",
              "Vendor": "AMD",
              "Feature": "AntiLag",
              "GpuName": "AMD Radeon RX 9070 XT",
              "GpuUniqueId": 1,
              "DisplayName": null,
              "DisplayIndex": null,
              "Requested": true,
              "Before": { "Supported": true, "Enabled": false, "Level": 0, "Note": null },
              "RelatedBefore": { "Chill": { "Supported": true, "Enabled": true, "Level": null, "Note": null } },
              "Status": "Written",
              "Detail": "Recorded before the write.",
              "After": null,
              "RelatedAfter": null
            }
            """;
        Store.WriteGpuChange(id, legacy);

        var vendor = Assert.Single(Assert.Single(Recover().Recovered).Vendor!);

        Assert.Equal(VendorSettlementOutcome.LeftForUndo, vendor.Outcome);
        Assert.Equal(legacy, Store.ReadGpuChange(id));
    }
}
