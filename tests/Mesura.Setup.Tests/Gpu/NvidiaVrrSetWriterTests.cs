using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Platform.Windows.Gpu;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 P6: the NVIDIA writer's side of the variable-refresh set (policy 11) and the engine's way to it (<see cref="WindowsWriter.SetGpuValue"/>). V-Sync, read only for the command line, is written only
/// as the set's second half: only <c>FORCEON</c>, only with the refresh rate the cap was worked out for, only while the Base Profile's frame limit is that cap and NVIDIA reports one active display with
/// variable refresh on; its record says so, and only such a record is undone. Against the fake NVAPI: model validation only (HW-N4 is the owner's, with a real G-SYNC display).
/// </summary>
[Collection("fake-nvapi")]
public sealed class NvidiaVrrSetWriterTests : IDisposable
{
    private const uint VsyncId = 0x00A879CF;
    private const uint FrameId = 0x10835002;
    private static readonly uint ForceOn = DrsSettings.VerticalSync.Named["FORCEON"];
    private static readonly uint ForceOff = DrsSettings.VerticalSync.Named["FORCEOFF"];

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-nvidia-set-").FullName;
    private NvidiaReport _displays = Displays((true, true));
    private long _tick;

    public NvidiaVrrSetWriterTests()
    {
        FakeNvapi.Reset();
        FakeNvapi.BaseSettings[VsyncId] = new FakeNvSetting(ForceOff); // a .nip's global V-Sync off: the set overrides it (OD-1) and undo gives it back
    }

    public void Dispose()
    {
        FakeNvapi.Reset();
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private static NvidiaReport Displays(params (bool Active, bool Vrr)[] displays) =>
        new(NvidiaAvailability.Available, "591.00", "r590", [new NvidiaGpuReport(0, "NVIDIA GeForce RTX 3080",
            [.. displays.Select((d, i) => new NvidiaDisplayReport(i, $@"\\.\DISPLAY{i + 1}", d.Active, true, false, true, d.Vrr, d.Vrr, d.Vrr, null))])], [], null);

    private static GpuRoleAssessment Roles() =>
        GpuRoles.Assess([new GpuAdapterFact("N", "NVIDIA GeForce RTX 3080", DrsSettings.NvidiaVendorId, 0x2206, 0xA1, false, true, "1.0", 0)], null, ["N"]);

    private NvidiaDrsWriter Writer() =>
        new(Store, static () => FakeNvapi.EntryPoints(), Roles, () => new DateTimeOffset(2026, 11, 27, 3, 0, 0, TimeSpan.Zero).AddTicks(++_tick), () => _displays);

    private static NvidiaChange Vsync(double? hz = 144, uint? value = null) => new(DrsSettings.VerticalSync, value ?? ForceOn, hz);

    private static NvidiaChange Cap(uint cap = 138) => new(DrsSettings.FrameRateLimit, cap);

    private string VsyncOnly(int n) => GpuChangeId.New("nvidia", new DateTimeOffset(2026, 11, 27, 4, 0, 0, TimeSpan.Zero).AddTicks(n));

    [Fact]
    public void Vsync_goes_on_beside_the_cap_and_its_record_says_it_is_the_sets()
    {
        var writer = Writer();
        Assert.Equal(GpuChangeStatus.Applied, writer.ApplySet([(Cap() with { VrrSetRefreshHz = 144 }, VsyncOnly(1)), (Vsync(), VsyncOnly(2))]).Status);
        var applied = writer.ApplySet([]); // nothing named: refused, nothing written
        Assert.Equal(GpuChangeStatus.NotWritten, applied.Status);

        var record = NvidiaChangeRecord.FromJson(Store.ReadNvidiaChange(VsyncOnly(2))!)!;
        Assert.Equal(new FakeNvSetting(ForceOn), FakeNvapi.BaseSettings[VsyncId]);
        Assert.Equal(NvidiaChangeRecord.VrrSet, record.Set);
        Assert.True(DrsRules.IsTrustworthy(record, out _, out var problem), problem);

        // Undo gives the .nip's V-Sync off back exactly (OD-1), and only V-Sync.
        Assert.Equal(GpuChangeStatus.Reverted, writer.Revert(record.Id, apply: true).Status);
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
        Assert.Equal(new FakeNvSetting(138), FakeNvapi.BaseSettings[FrameId]);
    }

    [Fact]
    public void F2_02_undoing_one_half_of_the_set_on_the_command_line_says_what_it_leaves()
    {
        var writer = Writer();
        Assert.Equal(GpuChangeStatus.Applied, writer.ApplySet([(Cap() with { VrrSetRefreshHz = 144 }, VsyncOnly(1)), (Vsync(), VsyncOnly(2))]).Status);

        // Policy 11 §6: a half may be undone alone, with the warning; the preview says it before anything is done.
        var preview = writer.Revert(VsyncOnly(1), apply: false);
        Assert.Contains(NvidiaDrsWriter.VrrSetHalfNote(DrsSettings.FrameRateLimit), preview.Notes);
        Assert.Contains("latency", preview.Notes.Single(), StringComparison.Ordinal);

        var limit = writer.Revert(VsyncOnly(1), apply: true);
        Assert.Equal(GpuChangeStatus.Reverted, limit.Status);
        Assert.Contains(NvidiaDrsWriter.VrrSetHalfNote(DrsSettings.FrameRateLimit), limit.Notes);
        Assert.Contains("windows revert --run", limit.Notes.Single(), StringComparison.Ordinal);

        var vsync = writer.Revert(VsyncOnly(2), apply: true);
        Assert.Equal(GpuChangeStatus.Reverted, vsync.Status);
        Assert.Contains(NvidiaDrsWriter.VrrSetHalfNote(DrsSettings.VerticalSync), vsync.Notes);
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));
    }

    [Fact]
    public void F2_02_a_base_profile_change_outside_the_set_carries_no_half_warning()
    {
        var writer = Writer();
        var applied = writer.Apply(new NvidiaChange(DrsSettings.PowerMode, 1));

        Assert.Empty(writer.Revert(applied.Record!.Id, apply: true).Notes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(144.0)]
    public void Vsync_is_never_written_on_its_own_only_inside_the_set_transaction(double? hz)
    {
        // 1.0 P7: the single-setting path refuses V-Sync whatever it is told: the command line's read-only rule, and the set has its own transaction.
        var outcome = Writer().Apply(Vsync(hz));
        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Null(outcome.Record);
    }

    [Fact]
    public void Inside_the_set_vsync_is_never_forced_off()
    {
        var outcome = Writer().ApplySet([(Cap() with { VrrSetRefreshHz = 144 }, VsyncOnly(3)), (Vsync(value: ForceOff), VsyncOnly(4))]);
        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Contains("never forces it off", outcome.Message, StringComparison.Ordinal);
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Theory]
    [InlineData(0u)]     // no cap at all
    [InlineData(116u)]   // a cap for another refresh rate, set outside the set
    public void Vsync_alone_is_refused_unless_the_base_profile_holds_mesuras_cap_for_this_refresh_rate(uint cap)
    {
        if (cap > 0)
        {
            FakeNvapi.BaseSettings[FrameId] = new FakeNvSetting(cap);
        }

        var outcome = Writer().ApplySet([(Vsync(144), VsyncOnly(5))]);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Contains("only beside the frame limit at 138", outcome.Message, StringComparison.Ordinal);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Empty(outcome.Records);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void The_set_is_refused_unless_nvidia_reports_one_active_display_with_variable_refresh_on(int displays, bool vrr)
    {
        _displays = displays == 2 ? Displays((true, true), (true, true)) : Displays((true, vrr));

        var outcome = Writer().ApplySet([(Cap() with { VrrSetRefreshHz = 144 }, VsyncOnly(6)), (Vsync(), VsyncOnly(7))]);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Empty(FakeNvapi.Writes);
    }

    [Fact]
    public void A_vsync_record_without_the_set_or_with_another_value_is_never_undone()
    {
        var record = Writer().ApplySet([(Cap() with { VrrSetRefreshHz = 144 }, VsyncOnly(8)), (Vsync(), VsyncOnly(9))]).Records[1];

        Assert.True(DrsRules.IsTrustworthy(record, out _, out _));
        Assert.False(DrsRules.IsTrustworthy(record with { Set = null }, out _, out _));
        Assert.False(DrsRules.IsTrustworthy(record with { Requested = ForceOff }, out _, out _));
        Assert.False(DrsRules.IsTrustworthy(record with { Set = "other" }, out _, out _));
    }

    [Fact]
    public void The_engine_path_undoes_each_half_by_its_nvidia_id_and_refuses_vsync_outside_the_set()
    {
        var writer = new WindowsWriter(new UserContext("S-1-5-21-1", "user", "", true)) { DrsWriter = Writer };
        var capId = VsyncOnly(10);
        var vsyncId = VsyncOnly(11);

        writer.SetGpuSet([(new GpuWriteRequest("nvidia", "frame-limit", 0, true, 138, null, 144), capId), (new GpuWriteRequest("nvidia", "vsync", 0, true, ForceOn, null, 144), vsyncId)]);
        Assert.Equal(new FakeNvSetting(ForceOn), FakeNvapi.BaseSettings[VsyncId]);

        writer.UndoGpuChange(vsyncId);
        writer.UndoGpuChange(capId);
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));

        // An id of another maker, or V-Sync through the single-setting path, is refused (nothing left) before NVAPI is touched.
        Assert.Throws<ArgumentException>(() => writer.SetGpuValue(new GpuWriteRequest("nvidia", "power-mode", 0, true, 1, null, null), GpuChangeId.New("antilag", DateTimeOffset.UtcNow)));
        var refused = Assert.Throws<GpuWriteException>(() => writer.SetGpuValue(new GpuWriteRequest("nvidia", "vsync", 0, true, ForceOn, null, 144), GpuChangeId.New("nvidia", DateTimeOffset.UtcNow)));
        Assert.True(refused.NothingLeft);
    }
    // ---- 1.0 P7: the set as one transaction (one DRS session, one save) ----------------------------------------------------------------------------------------

    private string Id(int n) => GpuChangeId.New("nvidia", new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero).AddTicks(n));

    private List<(NvidiaChange, string)> Set(double hz = 144, uint cap = 138) =>
        [(new NvidiaChange(DrsSettings.FrameRateLimit, cap, hz), Id(1)), (new NvidiaChange(DrsSettings.VerticalSync, ForceOn, hz), Id(2))];

    [Fact]
    public void The_set_is_staged_in_one_session_and_committed_by_one_save()
    {
        FakeNvapi.BaseSettings[0x1057EB71] = new FakeNvSetting(3); // unrelated: power mode from a .nip, never touched
        var before = new Dictionary<uint, FakeNvSetting>(FakeNvapi.BaseSettings);

        var outcome = Writer().ApplySet(Set());

        Assert.Equal(GpuChangeStatus.Applied, outcome.Status);
        Assert.Equal([$"set 0x{FrameId:X8}=138", $"set 0x{VsyncId:X8}={ForceOn}", "save"], FakeNvapi.Writes);
        Assert.Equal(new FakeNvSetting(138), FakeNvapi.BaseSettings[FrameId]);
        Assert.Equal(new FakeNvSetting(ForceOn), FakeNvapi.BaseSettings[VsyncId]);
        Assert.Equal(before[0x1057EB71], FakeNvapi.BaseSettings[0x1057EB71]);
        Assert.All(outcome.Records, r => Assert.Equal((GpuChangeStatus.Applied, NvidiaChangeRecord.VrrSet), (r.Status, r.Set)));
        Assert.All(outcome.Records, r => Assert.True(DrsRules.IsTrustworthy(r, out _, out var problem), problem));
        Assert.Equal(FakeNvapi.SessionsOpened, FakeNvapi.SessionsDestroyed);
    }

    [Fact]
    public void Each_half_is_undone_exactly_and_the_profile_is_never_reset()
    {
        var writer = Writer();
        var outcome = writer.ApplySet(Set());

        foreach (var record in Enumerable.Reverse(outcome.Records))
        {
            Assert.Equal(GpuChangeStatus.Reverted, writer.Revert(record.Id, apply: true).Status);
        }

        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]); // the .nip's value, exactly
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));                  // absent again, not an explicit 0
        Assert.DoesNotContain(0xfa5f6134u, FakeNvapi.Requested);                    // RestoreProfileDefault never asked for
    }

    [Theory]
    [InlineData("two-displays")]
    [InlineData("vrr-off")]
    [InlineData("wrong-cap")]
    [InlineData("global-not-base")]
    public void A_condition_that_fails_before_the_write_records_and_writes_nothing(string condition)
    {
        var items = Set();
        switch (condition)
        {
            case "two-displays": _displays = Displays((true, true), (true, true)); break;
            case "vrr-off": _displays = Displays((true, false)); break;
            case "wrong-cap": items = Set(cap: 116); break;
            default: FakeNvapi.GlobalIsBase = false; break;
        }

        var outcome = Writer().ApplySet(items);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Empty(outcome.Records);
        Assert.Empty(FakeNvapi.Writes);
        Assert.Empty(Store.ListNvidiaChanges());
    }

    [Fact]
    public void A_half_the_driver_refuses_while_staging_is_never_saved_and_both_records_say_so()
    {
        var calls = 0;
        FakeNvapi.OnSet = () => { if (++calls == 2) { FakeNvapi.SetStatus = -158; } }; // SET_NOT_ALLOWED for V-Sync

        var outcome = Writer().ApplySet(Set());

        Assert.Equal(GpuChangeStatus.Failed, outcome.Status);
        Assert.DoesNotContain("save", FakeNvapi.Writes);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId)); // the staged limit went with the session
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
        Assert.All(outcome.Records, r => Assert.Equal(GpuChangeStatus.Failed, r.Status));
    }

    [Fact]
    public void A_failed_save_leaves_nothing_and_a_failed_save_that_kept_the_values_is_put_back()
    {
        FakeNvapi.SaveStatus = -1;
        var failed = Writer().ApplySet(Set());
        Assert.Equal(GpuChangeStatus.Failed, failed.Status);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));

        // A non-atomic save (A4): it reports failure and keeps the values all the same. Never applied. Putting them back needs a save too, which keeps failing here: the set says the put-back
        // did not finish and keeps both records, and undo finishes it once the driver saves again.
        FakeNvapi.Reset();
        FakeNvapi.BaseSettings[VsyncId] = new FakeNvSetting(ForceOff);
        FakeNvapi.SaveStatus = -1;
        FakeNvapi.SaveKeepsAnyway = true;
        var writer = Writer();
        var kept = writer.ApplySet([(new NvidiaChange(DrsSettings.FrameRateLimit, 138, 144), Id(11)), (new NvidiaChange(DrsSettings.VerticalSync, ForceOn, 144), Id(12))]);
        Assert.Equal(GpuChangeStatus.RevertIncomplete, kept.Status);
        Assert.DoesNotContain(kept.Records, r => r.Status == GpuChangeStatus.Applied);

        FakeNvapi.SaveStatus = 0;
        FakeNvapi.SaveKeepsAnyway = false;
        foreach (var record in Enumerable.Reverse(kept.Records))
        {
            Assert.Equal(GpuChangeStatus.Reverted, writer.Revert(record.Id, apply: true).Status);
        }

        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
    }

    [Fact]
    public void A_set_the_read_back_shows_only_half_of_is_put_back_and_never_called_applied()
    {
        var calls = 0;
        FakeNvapi.OnSet = () => { if (++calls == 2) { FakeNvapi.IgnoresWrites = true; } }; // the driver keeps the limit but not V-Sync

        var outcome = Writer().ApplySet(Set());

        FakeNvapi.IgnoresWrites = false;
        Assert.Equal(GpuChangeStatus.NotConfirmed, outcome.Status);
        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));                 // the half that took was put back
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
        Assert.DoesNotContain(outcome.Records, r => r.Status == GpuChangeStatus.Applied);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_set_interrupted_after_its_records_is_settled_from_them(bool savedBeforeTheCrash)
    {
        // Records are on disk before the driver is touched; the process dies before (or right after) the save and never writes the outcome. Undo settles each half from its record.
        var writer = Writer();
        var records = writer.ApplySet(Set()).Records;
        foreach (var record in records)
        {
            Store.WriteNvidiaChange(record.Id, (record with { Status = GpuChangeStatus.Written, After = null }).ToJson());
        }

        if (!savedBeforeTheCrash)
        {
            FakeNvapi.BaseSettings.Remove(FrameId);
            FakeNvapi.BaseSettings[VsyncId] = new FakeNvSetting(ForceOff);
        }

        foreach (var record in Enumerable.Reverse(records))
        {
            var settled = writer.Revert(record.Id, apply: true);
            Assert.Equal(savedBeforeTheCrash ? GpuChangeStatus.Reverted : GpuChangeStatus.NotWritten, settled.Status);
        }

        Assert.False(FakeNvapi.BaseSettings.ContainsKey(FrameId));
        Assert.Equal(new FakeNvSetting(ForceOff), FakeNvapi.BaseSettings[VsyncId]);
    }

    [Fact]
    public void Only_the_vsync_half_goes_in_when_the_profile_already_holds_mesuras_cap()
    {
        FakeNvapi.BaseSettings[FrameId] = new FakeNvSetting(138);
        var outcome = Writer().ApplySet([(new NvidiaChange(DrsSettings.VerticalSync, ForceOn, 144), Id(21))]);
        Assert.Equal(GpuChangeStatus.Applied, outcome.Status);

        FakeNvapi.BaseSettings[FrameId] = new FakeNvSetting(120); // a cap for another rate: V-Sync is refused
        FakeNvapi.BaseSettings[VsyncId] = new FakeNvSetting(ForceOff);
        Assert.Equal(GpuChangeStatus.NotWritten, Writer().ApplySet([(new NvidiaChange(DrsSettings.VerticalSync, ForceOn, 144), Id(22))]).Status);
    }

    [Fact]
    public void The_engine_path_writes_the_set_once_and_says_whether_anything_remains()
    {
        var writer = new WindowsWriter(new UserContext("S-1-5-21-1", "user", "", true)) { DrsWriter = Writer };
        writer.SetGpuSet([(new GpuWriteRequest("nvidia", "frame-limit", 0, true, 138, null, 144), Id(31)), (new GpuWriteRequest("nvidia", "vsync", 0, true, ForceOn, null, 144), Id(32))]);
        Assert.Single(FakeNvapi.Writes, "save");

        _displays = Displays((true, true), (true, true));
        var refused = Assert.Throws<GpuWriteException>(() => writer.SetGpuSet([(new GpuWriteRequest("nvidia", "vsync", 0, true, ForceOn, null, 144), Id(33))]));
        Assert.True(refused.NothingLeft);
        Assert.Throws<ArgumentException>(() => writer.SetGpuSet([(new GpuWriteRequest("nvidia", "power-mode", 0, true, 1, null, 144), Id(34))]));
    }
}